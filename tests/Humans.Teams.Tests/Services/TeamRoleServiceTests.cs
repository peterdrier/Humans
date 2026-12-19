using Humans.Roles.Contracts;
using Humans.Base.Interfaces;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Auth.Data;
using Humans.Auth.Domain;
using Humans.Auth.Services;
using Humans.Base.Constants;
using Humans.Email.Contracts;
using Humans.Google.Contracts;
using Humans.Google.Data;
using Humans.Google.Services;
using Humans.Teams.Contracts;
using Humans.Teams.Data;
using Humans.Teams.Domain;
using Humans.Teams.Tests.Infrastructure;
using Humans.Users.Contracts;
using Humans.Teams.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SlotPriority = Humans.Teams.Contracts.SlotPriority;
using SystemRoleService = Humans.Auth.Services.SystemRoleService;
using TeamService = Humans.Teams.Services.TeamService;

namespace Humans.Teams.Tests.Services;

public sealed class TeamRoleServiceTests : TeamsTestHarness
{
    private readonly FakeCurrentUserContext _caller = new();
    private readonly TeamService _service;
    private readonly ISystemTeamSync _systemTeamSync = Substitute.For<ISystemTeamSync>();
    private readonly IRoleWrite _roleWrite = Substitute.For<IRoleWrite>();
    private readonly IRoleService _roles = TestRoles.With();

    public TeamRoleServiceTests() : base(Instant.FromUtc(2026, 3, 11, 12, 0))
    {
        var systemRoleService = new SystemRoleService(
            new SystemRoleRepository(AuthDbFactory),
            Substitute.For<IUserService>(),
            AuditLog,
            Notifier,
            new CachingSystemRoleService(
                Substitute.For<IServiceScopeFactory>(), Clock,
                NullLogger<CachingSystemRoleService>.Instance),
            new RoleCatalog(new RoleDefinition[]
            {
                new(RoleNames.Admin, "Admin", "", ""),
                new(RoleNames.Board, "Board", "", ""),
                new(TeamsRoles.TeamsAdmin, "Teams Admin", "", ""),
            }),
            Clock,
            NullLogger<SystemRoleService>.Instance,
            Substitute.For<Humans.Base.Authorization.ICurrentUserContext>(),
            []);
        var teamResourceService = Substitute.For<ITeamResourceService>();
        teamResourceService
            .GetTeamResourceSummariesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamResourceSummary>());
        var userService = NewDbBackedUserService();
        var googleOutboxService = new GoogleSyncOutboxService(
            new GoogleSyncOutboxRepository(GoogleDbFactory));
        var serviceProvider = new ServiceLocatorBuilder()
            .With<ITeamManagement>()
            .With<ISystemRoleService>(systemRoleService)
            .With<IEmailService>()
            .With(_systemTeamSync)
            .With(_roleWrite)
            .With(_roles)
            .With<IGoogleSyncOutboxService>(googleOutboxService)
            .With(teamResourceService)
            .With(userService)
            .With(userService)
            .Build();
        _service = new TeamService(
            new TeamRepository(TeamsDbFactory),
            AuditLog,
            Notifier,
            TestTeamPermissions.Create(systemRoleService, () => _service!, _caller), systemRoleService, _caller,
            serviceProvider,
            Clock,
            NullLogger<TeamService>.Instance);
    }

    [HumansFact]
    public async Task LeaveTeamAsync_CleansUpRoleAssignments()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var role = SeedRoleDefinition(team);
        var member = SeedMember(team, user);
        SeedSystemRole(role, member, slotIndex: 0);
        await SaveAllAsync();

        await _service.As(_caller, user.Id).LeaveTeamAsync(team.Id);

        // The service persists through its own context; clear the tracker to re-read from the store.
        ClearAllTrackers();

        var assignments = await TeamsDb.Set<TeamRoleAssignment>()
            .AsNoTracking()
            .Where(a => a.TeamMemberId == member.Id)
            .ToListAsync();
        assignments.Should().BeEmpty();

        var memberInDb = await TeamsDb.TeamMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == member.Id);
        memberInDb!.LeftAt.Should().NotBeNull();
        await _roleWrite.Received(1).RemoveAsync(TeamOwner.Of(team.Id), user.Id, user.Id, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RevokeAllMembershipsAsync_RemovesTheirRolesOnEveryTeam()
    {
        var user = SeedUser("User");
        var first = SeedTeam("First");
        var second = SeedTeam("Second");
        SeedMember(first, user);
        SeedMember(second, user);
        await SaveAllAsync();

        await _service.RevokeAllMembershipsAsync(user.Id);

        await _roleWrite.Received(1).RemoveAsync(TeamOwner.Of(first.Id), user.Id, user.Id, Arg.Any<CancellationToken>());
        await _roleWrite.Received(1).RemoveAsync(TeamOwner.Of(second.Id), user.Id, user.Id, Arg.Any<CancellationToken>());
    }

    private TeamMember SeedMember(Team team, User user)
    {
        var member = new TeamMember
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = user.Id,
            Role = TeamMemberRole.Member,
            JoinedAt = Clock.GetCurrentInstant(),
        };
        TeamsDb.TeamMembers.Add(member);
        return member;
    }

    private TeamRoleDefinition SeedRoleDefinition(Team team)
    {
        var definition = new TeamRoleDefinition
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            Name = "Designer",
            SlotCount = 2,
            Priorities = [SlotPriority.Critical, SlotPriority.Important],
            SortOrder = 1,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        TeamsDb.Set<TeamRoleDefinition>().Add(definition);
        return definition;
    }

    private void SeedAdminRole(User user)
    {
        AuthDb.SystemRoles.Add(new SystemRole
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            RoleName = RoleNames.Admin,
            ValidFrom = Clock.GetCurrentInstant() - Duration.FromDays(1),
            CreatedAt = Clock.GetCurrentInstant(),
            CreatedByUserId = user.Id,
        });
        AuthDb.SaveChanges();
    }

    private void SeedSystemRole(TeamRoleDefinition definition, TeamMember member, int slotIndex)
    {
        TeamsDb.Set<TeamRoleAssignment>().Add(new TeamRoleAssignment
        {
            Id = Guid.NewGuid(),
            TeamRoleDefinitionId = definition.Id,
            TeamMemberId = member.Id,
            SlotIndex = slotIndex,
            AssignedAt = Clock.GetCurrentInstant(),
            AssignedByUserId = member.UserId,
        });
    }
}
