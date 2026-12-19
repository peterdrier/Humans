using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Auth.Data;
using Humans.Auth.Domain;
using Humans.Auth.Services;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Google.Contracts;
using Humans.Roles.Contracts;
using Humans.Teams.Contracts;
using Humans.Teams.Domain;
using Humans.Teams.Data;
using Humans.Teams.Tests.Infrastructure;
using Humans.Teams.Services;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using RolePeriod = Humans.Teams.Contracts.RolePeriod;
using SlotPriority = Humans.Teams.Contracts.SlotPriority;
using TeamService = Humans.Teams.Services.TeamService;

namespace Humans.Teams.Tests.Services;

public sealed class TeamRoleMoveTests : TeamsTestHarness
{
    private readonly FakeCurrentUserContext _caller = new();
    private readonly TeamService _service;
    private readonly IRoleWrite _roleWrite = Substitute.For<IRoleWrite>();
    private readonly IRoleService _roles = TestRoles.With();
    private readonly Guid _actor = Guid.NewGuid();

    public TeamRoleMoveTests() : base(Instant.FromUtc(2026, 11, 29, 12, 0))
    {
        var systemRoleService = new SystemRoleService(
            new SystemRoleRepository(AuthDbFactory),
            Substitute.For<IUserService>(),
            AuditLog,
            Notifier,
            new CachingSystemRoleService(Substitute.For<IServiceScopeFactory>(), Clock, NullLogger<CachingSystemRoleService>.Instance),
            new RoleCatalog(new RoleDefinition[] { new(RoleNames.Admin, "Admin", "", "") }),
            Clock,
            NullLogger<SystemRoleService>.Instance,
            Substitute.For<Humans.Base.Authorization.ICurrentUserContext>(),
            []);
        var userService = NewDbBackedUserService();
        var serviceProvider = new ServiceLocatorBuilder()
            .With<ITeamManagement>()
            .With<ISystemRoleService>(systemRoleService)
            .With<ISystemTeamSync>()
            .With(_roleWrite)
            .With(_roles)
            .With<ITeamResourceService>()
            .With(userService)
            .With(userService)
            .Build();
        _service = new TeamService(
            new TeamRepository(TeamsDbFactory), AuditLog, Notifier,
            TestTeamPermissions.Create(systemRoleService, () => _service!, _caller), systemRoleService, _caller, serviceProvider, Clock,
            NullLogger<TeamService>.Instance);
        _roleWrite.ImportAsync(default!, default!, default).ReturnsForAnyArgs((string?)null);
    }

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    [HumansFact]
    public async Task MoveRolesAsync_ManagementRole_ImportsCoordinatorThenDeletesOldRows()
    {
        var team = SeedTeam("Kitchen");
        var holder = SeedUser("Chef");
        var definition = SeedRole(team, "Coordinator", slots: 2, management: true, (SeedTeamMember(team.Id, holder.Id), 1));
        await SaveAllAsync(Ct);

        var moved = await _service.MoveRolesAsync(_actor, Ct);

        moved.Should().Be(1);
        await _roleWrite.Received(1).ImportAsync(TeamOwner.Of(team.Id),
            Arg.Is<RoleImport>(i => i.Id == definition.Id && i.IsCoordinator && i.SlotCount == 2
                && i.Holders.Count == 1 && i.Holders[0].UserId == holder.Id && i.Holders[0].Slot == 1
                && i.Holders[0].AssignedAt == Clock.GetCurrentInstant()),
            _actor, Arg.Any<CancellationToken>());
        (await TeamsDb.TeamRoleDefinitions.AnyAsync(Ct)).Should().BeFalse();
        (await TeamsDb.TeamRoleAssignments.AnyAsync(Ct)).Should().BeFalse();
    }

    [HumansFact]
    public async Task GetRoleMoveRowsAsync_EmptyRole_ListsVacantRow()
    {
        var team = SeedTeam("Kitchen");
        SeedRole(team, "Dishwasher");
        await SaveAllAsync(Ct);

        var rows = await _service.GetRoleMoveRowsAsync(Ct);

        rows.Should().ContainSingle().Which.Should().Be(new RoleMoveRow("Kitchen", "Dishwasher", "(vacant)", string.Empty));
    }

    [HumansFact]
    public async Task MoveRolesAsync_FormerMember_NotSeated()
    {
        var team = SeedTeam("Kitchen");
        var left = SeedUser("Gone");
        SeedRole(team, "Dishwasher", slots: 1, management: false,
            (SeedTeamMember(team.Id, left.Id, leftAt: Clock.GetCurrentInstant()), 0));
        await SaveAllAsync(Ct);

        await _service.MoveRolesAsync(_actor, Ct);

        await _roleWrite.Received(1).ImportAsync(Arg.Any<Humans.Base.Authorization.Owner>(),
            Arg.Is<RoleImport>(i => i.Holders.Count == 0), _actor, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task MoveRolesAsync_AlreadyLanded_OnlyDeletesOldRows()
    {
        var team = SeedTeam("Kitchen");
        var definition = SeedRole(team, "Dishwasher");
        await SaveAllAsync(Ct);
        _roles.GetRolesAsync(Arg.Any<CancellationToken>()).Returns([RolesRole(team.Id, "Renamed", definition.Id)]);

        var moved = await _service.MoveRolesAsync(_actor, Ct);

        moved.Should().Be(1);
        await _roleWrite.DidNotReceiveWithAnyArgs().ImportAsync(default!, default!, default);
        (await TeamsDb.TeamRoleDefinitions.AnyAsync(Ct)).Should().BeFalse();
    }

    [HumansFact]
    public async Task MoveRolesAsync_ImportRefused_KeepsOldRows()
    {
        var team = SeedTeam("Kitchen");
        SeedRole(team, "Dishwasher");
        await SaveAllAsync(Ct);
        _roleWrite.ImportAsync(default!, default!, default).ReturnsForAnyArgs("no");

        var moved = await _service.MoveRolesAsync(_actor, Ct);

        moved.Should().Be(0);
        (await TeamsDb.TeamRoleDefinitions.CountAsync(Ct)).Should().Be(1);
    }

    [HumansFact]
    public Task MoveRolesAsync_SameLinkRole_StaysListed() =>
        AssertBlockedAsync("Shift lead", false, true, _ => []);

    [HumansFact]
    public Task MoveRolesAsync_NoLink_StaysListed() =>
        AssertBlockedAsync("!!!", false, false, _ => []);

    [HumansFact]
    public Task MoveRolesAsync_SlugClash_StaysListed() => AssertBlockedAsync("Shift lead", false, false,
        teamId => [RolesRole(teamId, "Lead of shifts") with { CustomSlug = "shift-lead" }]);

    [HumansFact]
    public Task MoveRolesAsync_SecondCoordinator_StaysListed() => AssertBlockedAsync("Shift lead", true, false,
        teamId => [RolesRole(teamId, "Leads") with { IsCoordinator = true }]);

    [HumansFact]
    public Task MoveRolesAsync_PublicNameDiffers_StaysListed() => AssertBlockedAsync("Shift lead", false, false,
        teamId => [RolesRole(teamId, "shift lead") with { IsPublic = false }]);

    [HumansFact]
    public Task MoveRolesAsync_TooFewSlots_StaysListed() => AssertBlockedAsync("Shift lead", false, false,
        teamId => [RolesRole(teamId, "SHIFT LEAD") with { Holders = [new(Guid.NewGuid(), 0)] }]);

    private async Task AssertBlockedAsync(
        string roleName, bool management, bool addSameLink, Func<Guid, IReadOnlyList<RoleInfo>> publicRoles)
    {
        var team = SeedTeam("Kitchen");
        var holder = SeedTeamMember(team.Id, SeedUser("Chef").Id);
        SeedRole(team, roleName, slots: 1, management: management, (holder, 0));
        if (addSameLink)
            SeedRole(team, "Shift-lead");
        await SaveAllAsync(Ct);
        _roles.GetRolesAsync(Arg.Any<CancellationToken>()).Returns(publicRoles(team.Id));

        var moved = await _service.MoveRolesAsync(_actor, Ct);

        moved.Should().Be(0);
        await _roleWrite.DidNotReceiveWithAnyArgs().ImportAsync(default!, default!, default);
        (await _service.GetRoleMoveRowsAsync(Ct)).Should().NotBeEmpty().And.OnlyContain(r => r.Note.Length > 0);
    }

    [HumansFact]
    public async Task MoveRolesAsync_SameNameRoleWithRoom_Merges()
    {
        var team = SeedTeam("Kitchen");
        SeedRole(team, "Shift lead", slots: 1, management: false, (SeedTeamMember(team.Id, SeedUser("Chef").Id), 0));
        await SaveAllAsync(Ct);
        _roles.GetRolesAsync(Arg.Any<CancellationToken>()).Returns([RolesRole(team.Id, "shift lead")]);

        (await _service.MoveRolesAsync(_actor, Ct)).Should().Be(1);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task GetRoleMoveRowsAsync_InactiveOrSystemTeam_NotListed(bool system)
    {
        var team = system ? SeedTeam("Volunteers", Base.Enums.SystemTeamType.Volunteers) : SeedTeam("Old", isActive: false);
        SeedRole(team, "Lead");
        await SaveAllAsync(Ct);

        (await _service.GetRoleMoveRowsAsync(Ct)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateRoleDefinitionAsync_MovedTeam_Refuses()
    {
        var team = SeedTeam("Kitchen");
        var admin = SeedUser("Admin");
        AuthDb.SystemRoles.Add(new SystemRole
        {
            Id = Guid.NewGuid(),
            UserId = admin.Id,
            RoleName = RoleNames.Admin,
            ValidFrom = Clock.GetCurrentInstant() - Duration.FromDays(1),
            CreatedAt = Clock.GetCurrentInstant(),
        });
        await SaveAllAsync(Ct);
        _roles.GetRolesAsync(Arg.Any<CancellationToken>()).Returns([RolesRole(team.Id, "Coordinator")]);

        var result = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(
            team.Id, "Dishwasher", null, 1, [SlotPriority.None], 0, RolePeriod.YearRound, cancellationToken: Ct);

        result.Refusal.Should().Contain("moved");
        (await TeamsDb.TeamRoleDefinitions.AnyAsync(Ct)).Should().BeFalse();
    }

    private TeamRoleDefinition SeedRole(
        Team team, string name, int slots = 1, bool management = false, params (TeamMember Member, int Slot)[] holders)
    {
        var definition = new TeamRoleDefinition
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            Team = team,
            Name = name,
            SlotCount = slots,
            Priorities = [.. Enumerable.Repeat(SlotPriority.Important, slots)],
            IsManagement = management,
            Period = RolePeriod.YearRound,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        foreach (var (member, slot) in holders)
        {
            definition.Assignments.Add(new TeamRoleAssignment
            {
                Id = Guid.NewGuid(),
                TeamRoleDefinitionId = definition.Id,
                TeamMemberId = member.Id,
                TeamMember = member,
                SlotIndex = slot,
                AssignedAt = Clock.GetCurrentInstant(),
                AssignedByUserId = Guid.NewGuid(),
            });
        }

        TeamsDb.TeamRoleDefinitions.Add(definition);
        return definition;
    }

    private static RoleInfo RolesRole(Guid teamId, string name, Guid? id = null) => new(
        id ?? Guid.NewGuid(), TeamOwner.Of(teamId), name, Base.Helpers.SlugHelper.GenerateSlug(name), null, null,
        1, [], 0, Humans.Roles.Contracts.RolePeriod.YearRound, null, IsPublic: true, IsCoordinator: false, [], []);
}
