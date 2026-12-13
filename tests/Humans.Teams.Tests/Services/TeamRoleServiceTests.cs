using Humans.Roles.Contracts;
using Humans.Base.Interfaces;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Auth.Data;
using Humans.Auth.Domain;
using Humans.Auth.Services;
using Humans.Base.Constants;
using Humans.Base.Enums;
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
using RolePeriod = Humans.Teams.Contracts.RolePeriod;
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
            Substitute.For<Humans.Base.Authorization.ICurrentUserContext>());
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
    public async Task CreateRoleDefinitionAsync_ValidInput_CreatesDefinition()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(
            team.Id, "Designer", "Designs things", 2,
            [SlotPriority.Critical, SlotPriority.Important], 1, RolePeriod.YearRound);

        result.Definition!.Should().NotBeNull();
        result.Definition!.Name.Should().Be("Designer");
        result.Definition!.Description.Should().Be("Designs things");
        result.Definition!.SlotCount.Should().Be(2);
        result.Definition!.TeamId.Should().Be(team.Id);
        result.Definition!.SortOrder.Should().Be(1);
        result.Definition!.Priorities.Should().HaveCount(2);

        var inDb = await TeamsDb.Set<TeamRoleDefinition>()
            .FirstOrDefaultAsync(d => d.Id == result.Definition!.Id);
        inDb.Should().NotBeNull();
    }

    [HumansTheory]
    [Xunit.InlineData(false, 50, true)]
    [Xunit.InlineData(false, 51, false)]
    [Xunit.InlineData(true, 50, true)]
    [Xunit.InlineData(true, 51, false)]
    public async Task RoleDefinition_EnforcesSerializedPriorityLimit(bool update, int slots, bool succeeds)
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();
        Guid? definitionId = null;
        if (update)
        {
            var created = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(team.Id, "Existing", null, 1,
                [SlotPriority.Important], 0, RolePeriod.YearRound);
            definitionId = created.Definition!.Id;
        }
        AuditLog.ClearReceivedCalls();
        var priorities = Enumerable.Repeat(SlotPriority.Important, slots).ToList();

        var result = update
            ? await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(definitionId!.Value, "Changed", null, slots,
                priorities, 0, false, RolePeriod.YearRound)
            : await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(team.Id, "Changed", null, slots,
                priorities, 0, RolePeriod.YearRound);

        result.Succeeded.Should().Be(succeeds);
        var stored = await TeamsDb.Set<TeamRoleDefinition>().AsNoTracking().ToListAsync();
        if (succeeds)
            stored.Should().ContainSingle().Which.Priorities.Should().Equal(priorities);
        else
        {
            result.Refusal.Should().Be("There are too many slots with these priorities. Reduce the number of slots.");
            if (update)
                stored.Should().ContainSingle().Which.Name.Should().Be("Existing");
            else
                stored.Should().BeEmpty();
            AuditLog.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansFact]
    public async Task CreateRoleDefinitionAsync_AcceptsAUnicodeNameWithinTheStoredLimit()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();
        var name = "a" + string.Concat(Enumerable.Repeat("😀", 99));

        var result = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(team.Id, name, null, 1,
            [SlotPriority.Important], 0, RolePeriod.YearRound);

        result.Definition.Should().NotBeNull();
        result.Definition!.Name.Should().Be(name);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task RoleDefinition_NegativeEstimatedHours_RefusesWithoutMutationOrAudit(bool update)
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();
        Guid? definitionId = null;
        if (update)
        {
            var created = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(
                team.Id, "Coordinator", null, 1, [SlotPriority.Critical], 0, RolePeriod.YearRound,
                estimatedHours: 120);
            definitionId = created.Definition!.Id;
        }
        AuditLog.ClearReceivedCalls();

        var result = update
            ? await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(definitionId!.Value, "Changed", null, 1,
                [SlotPriority.Critical], 0, false, RolePeriod.YearRound,
                estimatedHours: -1)
            : await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(team.Id, "Coordinator", null, 1,
                [SlotPriority.Critical], 0, RolePeriod.YearRound,
                estimatedHours: -1);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("Estimated hours cannot be negative");
        var definitions = await TeamsDb.Set<TeamRoleDefinition>().AsNoTracking()
            .ToListAsync();
        if (update)
        {
            definitions.Should().ContainSingle().Which.EstimatedHours.Should().Be(120);
            definitions[0].Name.Should().Be("Coordinator");
        }
        else
            definitions.Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(0)]
    [Xunit.InlineData(120)]
    public async Task CreateRoleDefinitionAsync_WithEstimatedHours_PersistsValue(int hours)
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(
            team.Id, "Coordinator", null, 1,
            [SlotPriority.Critical], 0, RolePeriod.YearRound,
            estimatedHours: hours);

        result.Definition!.EstimatedHours.Should().Be(hours);

        var inDb = await TeamsDb.Set<TeamRoleDefinition>().FirstAsync(d => d.Id == result.Definition!.Id);
        inDb.EstimatedHours.Should().Be(hours);
    }

    [HumansFact]
    public async Task CreateRoleDefinitionAsync_WithoutEstimatedHours_DefaultsToNull()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(
            team.Id, "Coordinator", null, 1,
            [SlotPriority.Critical], 0, RolePeriod.YearRound);

        result.Definition!.EstimatedHours.Should().BeNull();
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_SetThenClearEstimatedHours_RoundTrips()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();

        var created = await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(
            team.Id, "Coordinator", null, 1,
            [SlotPriority.Critical], 0, RolePeriod.YearRound);

        var set = await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            created.Definition!.Id, "Coordinator", null, 1,
            [SlotPriority.Critical], 0, false, RolePeriod.YearRound,
            estimatedHours: 80);
        set.Definition!.EstimatedHours.Should().Be(80);

        var cleared = await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            created.Definition!.Id, "Coordinator", null, 1,
            [SlotPriority.Critical], 0, false, RolePeriod.YearRound,
            estimatedHours: null);
        cleared.Definition!.EstimatedHours.Should().BeNull();
    }

    [HumansFact]
    public async Task GetRoleDefinitionsAsync_SurfacesEstimatedHoursInSnapshot()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        await SaveAllAsync();

        await _service.As(_caller, admin.Id).CreateRoleDefinitionAsync(
            team.Id, "Coordinator", null, 1,
            [SlotPriority.Critical], 0, RolePeriod.YearRound,
            estimatedHours: 200);

        var snapshots = await _service.GetRoleDefinitionsAsync(team.Id);

        snapshots.Should().ContainSingle(s => s.Name == "Coordinator")
            .Which.EstimatedHours.Should().Be(200);
    }

    [HumansFact]
    public async Task DeleteRoleDefinitionAsync_ManagementRoleWithAssignments_ReturnsRefusal()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var mgmtRole = SeedRoleDefinition(team, "Coordinator", slotCount: 1, sortOrder: 0, isManagement: true);
        var member = SeedMember(team, user);
        SeedSystemRole(mgmtRole, member, slotIndex: 0);
        await SaveAllAsync();

        var act = () => _service.As(_caller, admin.Id).DeleteRoleDefinitionAsync(mgmtRole.Id);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*management role*");
    }

    [HumansFact]
    public async Task DeleteRoleDefinitionAsync_EmptyManagementRole_Deletes()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var mgmtRole = SeedRoleDefinition(team, "Lead", slotCount: 1, sortOrder: 0, isManagement: true);
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).DeleteRoleDefinitionAsync(mgmtRole.Id);

        result.Succeeded.Should().BeTrue();
        (await _service.GetRoleDefinitionsAsync(team.Id)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_CannotReduceSlotsBelowFilled()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user1 = SeedUser("User1");
        var user2 = SeedUser("User2");
        var role = SeedRoleDefinition(team, slotCount: 2, sortOrder: 1);
        var member1 = SeedMember(team, user1);
        var member2 = SeedMember(team, user2);
        SeedSystemRole(role, member1, slotIndex: 0);
        SeedSystemRole(role, member2, slotIndex: 1);
        await SaveAllAsync();

        var act = () => _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            role.Id, "Designer", null, 1,
            [SlotPriority.Critical], 1, false, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*Cannot reduce slot count*");
    }

    [HumansTheory]
    [Xunit.InlineData(3, 2, false)]
    [Xunit.InlineData(1, 2, true)]
    [Xunit.InlineData(3, 4, true)]
    public async Task UpdateRoleDefinitionAsync_Resize_PreservesOccupiedSlotPositions(
        int occupiedSlotIndex, int newSlotCount, bool succeeds)
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var holder = SeedUser("Holder");
        var role = SeedRoleDefinition(team, slotCount: 4);
        var member = SeedMember(team, holder);
        SeedSystemRole(role, member, occupiedSlotIndex);
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            role.Id, role.Name, role.Description, newSlotCount,
            Enumerable.Repeat(SlotPriority.None, newSlotCount).ToList(), role.SortOrder,
            role.IsManagement, role.Period);

        result.Succeeded.Should().Be(succeeds);
        ClearAllTrackers();
        var storedRole = await TeamsDb.TeamRoleDefinitions.AsNoTracking()
            .SingleAsync(d => d.Id == role.Id);
        storedRole.SlotCount.Should().Be(succeeds ? newSlotCount : 4);
        var storedAssignment = await TeamsDb.TeamRoleAssignments.AsNoTracking()
            .SingleAsync(a => a.TeamRoleDefinitionId == role.Id);
        storedAssignment.SlotIndex.Should().Be(occupiedSlotIndex);
        if (!succeeds)
        {
            result.Refusal.Should().Contain("Cannot reduce slot count");
            AuditLog.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_SetIsManagement_WhenAnotherRoleAlreadyManagement_ReturnsRefusal()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        SeedRoleDefinition(team, "Coordinator", slotCount: 1, sortOrder: 0, isManagement: true);
        var otherRole = SeedRoleDefinition(team, slotCount: 2, sortOrder: 1);
        await SaveAllAsync();

        var act = () => _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            otherRole.Id, "Designer", null, 2,
            [SlotPriority.Critical, SlotPriority.Important], 1, true, RolePeriod.YearRound);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*already marked as the management role*");
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_SetIsManagement_WhenNoOtherManagement_Succeeds()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var role = SeedRoleDefinition(team, "Lead", slotCount: 1, sortOrder: 0);
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            role.Id, "Lead", null, 1,
            [SlotPriority.Critical], 0, true, RolePeriod.YearRound);

        result.Definition!.IsManagement.Should().BeTrue();
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_OmittedManagementChange_PreservesExistingValue()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var role = SeedRoleDefinition(team, "Lead", slotCount: 1, sortOrder: 0, isManagement: true);
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            role.Id, "Lead", null, 1,
            [SlotPriority.Critical], 0, null, RolePeriod.YearRound);

        result.Definition!.IsManagement.Should().BeTrue();
    }

    [HumansFact]
    public async Task UpdateRoleDefinitionAsync_FlipIsManagementWithAssignees_MakesEachAssigneeACoordinator()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user1 = SeedUser("U1");
        var user2 = SeedUser("U2");
        var role = SeedRoleDefinition(team, "Lead", slotCount: 2, sortOrder: 0);
        var member1 = SeedMember(team, user1);
        var member2 = SeedMember(team, user2);
        SeedSystemRole(role, member1, slotIndex: 0);
        SeedSystemRole(role, member2, slotIndex: 1);
        await SaveAllAsync();

        await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
            role.Id, "Lead", null, 2,
            [SlotPriority.Critical, SlotPriority.Critical], 0,
            isManagement: true, RolePeriod.YearRound);

        (await _service.GetUserCoordinatedTeamIdsAsync(user1.Id))
            .Should().Contain(team.Id);
        (await _service.GetUserCoordinatedTeamIdsAsync(user2.Id))
            .Should().Contain(team.Id);

        ClearAllTrackers();
        var members = await TeamsDb.TeamMembers.AsNoTracking()
            .Where(m => m.TeamId == team.Id).ToListAsync();
        members.Should().HaveCount(2).And.OnlyContain(m => m.Role == TeamMemberRole.Coordinator);
        await _systemTeamSync.Received(1).SyncMembershipForUserAsync(
            user1.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
        await _systemTeamSync.Received(1).SyncMembershipForUserAsync(
            user2.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ManagementRoleDemotion_WithAssignedMembers_DemotesCoordinators(bool editRole)
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var mgmtRole = SeedRoleDefinition(team, "Coordinator", slotCount: 2, sortOrder: 0, isManagement: true);
        var member = SeedMember(team, user, TeamMemberRole.Coordinator);
        SeedSystemRole(mgmtRole, member, slotIndex: 0);
        await SaveAllAsync();

        var result = editRole
            ? await _service.As(_caller, admin.Id).UpdateRoleDefinitionAsync(
                mgmtRole.Id, mgmtRole.Name, null, 2, [SlotPriority.None, SlotPriority.None], 0,
                isManagement: false, mgmtRole.Period)
            : await _service.As(_caller, admin.Id).ToggleRoleIsManagementAsync(mgmtRole.Id);

        result.Definition!.IsManagement.Should().BeFalse();

        ClearAllTrackers();

        var roleInDb = await TeamsDb.Set<TeamRoleDefinition>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == mgmtRole.Id);
        roleInDb!.IsManagement.Should().BeFalse();

        var memberInDb = await TeamsDb.TeamMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == member.Id);
        memberInDb!.Role.Should().Be(TeamMemberRole.Member);
        await _systemTeamSync.Received(1).SyncMembershipForUserAsync(
            user.Id, SystemTeamType.Coordinators, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ToggleRoleIsManagementAsync_SetWithAssignedMembers_ReturnsRefusal()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var role = SeedRoleDefinition(team, slotCount: 2, sortOrder: 1);
        var member = SeedMember(team, user);
        SeedSystemRole(role, member, slotIndex: 0);
        await SaveAllAsync();

        var act = () => _service.As(_caller, admin.Id).ToggleRoleIsManagementAsync(role.Id);

        var refused = await act();
        refused.Succeeded.Should().BeFalse();
        refused.Refusal.Should().Match("*Cannot set IsManagement*");
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, true)]
    public async Task RoleAssignmentMutation_MissingRoleOrPermission_RefusesBeforeMutation(bool unassign, bool missingRole)
    {
        var actor = SeedUser("Actor");
        var team = SeedTeam("Test Team");
        var holder = SeedUser("Holder");
        var member = SeedMember(team, holder);
        var role = SeedRoleDefinition(team);
        await SaveAllAsync();
        var roleId = missingRole ? Guid.NewGuid() : role.Id;

        var result = unassign
            ? await _service.As(_caller, actor.Id).UnassignFromRoleAsync(roleId, member.Id)
            : await _service.As(_caller, actor.Id).AssignToRoleAsync(roleId, holder.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Contain(missingRole ? "not found" : "permission");
        (await TeamsDb.TeamRoleAssignments.CountAsync()).Should().Be(0);
        (await TeamsDb.TeamMembers.CountAsync()).Should().Be(1);
        (await GoogleDb.GoogleSyncOutboxEvents.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        _systemTeamSync.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task RoleAssignmentMutation_AlreadyAssignedOrMissingAssignment_RefusesWithoutAudit(bool unassign)
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var holder = SeedUser("Holder");
        var member = SeedMember(team, holder);
        var role = SeedRoleDefinition(team);
        if (!unassign) SeedSystemRole(role, member, 0);
        await SaveAllAsync();

        var result = unassign
            ? await _service.As(_caller, admin.Id).UnassignFromRoleAsync(role.Id, member.Id)
            : await _service.As(_caller, admin.Id).AssignToRoleAsync(role.Id, holder.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Contain(unassign ? "Assignment not found" : "already assigned");
        (await TeamsDb.TeamRoleAssignments.CountAsync()).Should().Be(unassign ? 0 : 1);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        _systemTeamSync.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AssignToRoleAsync_ValidMember_CreatesAssignment()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var role = SeedRoleDefinition(team, slotCount: 2, sortOrder: 1);
        SeedMember(team, user);
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).AssignToRoleAsync(role.Id, user.Id);

        result.Succeeded.Should().BeTrue();
        result.Assignment.Should().NotBeNull();
        result.Assignment!.TeamRoleDefinitionId.Should().Be(role.Id);
        result.Assignment!.SlotIndex.Should().Be(0);

        var inDb = await TeamsDb.Set<TeamRoleAssignment>()
            .FirstOrDefaultAsync(a => a.Id == result.Assignment!.Id);
        inDb.Should().NotBeNull();
    }

    [HumansFact(Timeout = 10000)]
    public async Task AssignToRoleAsync_NonMember_AutoAddsToTeam()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var role = SeedRoleDefinition(team, slotCount: 2, sortOrder: 1);
        // Deliberately not adding user as team member
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).AssignToRoleAsync(role.Id, user.Id);

        result.Succeeded.Should().BeTrue();
        result.Assignment.Should().NotBeNull();
        result.Assignment!.TeamRoleDefinitionId.Should().Be(role.Id);

        var memberInDb = await TeamsDb.TeamMembers
            .FirstOrDefaultAsync(tm => tm.TeamId == team.Id && tm.UserId == user.Id && tm.LeftAt == null);
        memberInDb.Should().NotBeNull();
    }

    [HumansFact]
    public async Task AssignToRoleAsync_NonMemberOnSystemTeam_ReturnsRefusal()
    {
        // System-team membership is sync-managed; role assignment must not be a
        // backdoor for injecting non-members (and firing Google sync side effects).
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Board", type: SystemTeamType.Board);
        var user = SeedUser("Outsider");
        var role = SeedRoleDefinition(team, "President", slotCount: 1, sortOrder: 1);
        // Deliberately not adding user as team member
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).AssignToRoleAsync(role.Id, user.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Contain("system team");

        var memberInDb = await TeamsDb.TeamMembers
            .FirstOrDefaultAsync(tm => tm.TeamId == team.Id && tm.UserId == user.Id && tm.LeftAt == null);
        memberInDb.Should().BeNull();
    }

    [HumansFact]
    public async Task AssignToRoleAsync_ExistingMemberOnSystemTeam_CreatesAssignment()
    {
        // The legitimate case: synced members of a system team (e.g. Board) can be
        // assigned to roles on that team without tripping the auto-add guard.
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Board", type: SystemTeamType.Board);
        var user = SeedUser("BoardMember");
        var role = SeedRoleDefinition(team, "President", slotCount: 1, sortOrder: 1);
        SeedMember(team, user);
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).AssignToRoleAsync(role.Id, user.Id);

        result.Succeeded.Should().BeTrue();
        result.Assignment.Should().NotBeNull();
        result.Assignment!.TeamRoleDefinitionId.Should().Be(role.Id);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task AssignToRoleAsync_AllSlotsFilled_RefusesWithoutMembershipOrOutbox(bool alreadyMember)
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user1 = SeedUser("User1");
        var user2 = SeedUser("User2");
        var role = SeedRoleDefinition(team, slotCount: 1, sortOrder: 1);
        var member1 = SeedMember(team, user1);
        if (alreadyMember)
            SeedMember(team, user2);
        else
            TeamsDb.TeamJoinRequests.Add(new TeamJoinRequest
            {
                Id = Guid.NewGuid(),
                TeamId = team.Id,
                UserId = user2.Id,
                RequestedAt = Clock.GetCurrentInstant()
            });
        SeedSystemRole(role, member1, slotIndex: 0);
        await SaveAllAsync();

        var result = await _service.As(_caller, admin.Id).AssignToRoleAsync(role.Id, user2.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Match("*slots*filled*");
        ClearAllTrackers();
        (await TeamsDb.TeamMembers.CountAsync()).Should().Be(alreadyMember ? 2 : 1);
        (await TeamsDb.TeamRoleAssignments.CountAsync()).Should().Be(1);
        if (!alreadyMember)
            (await TeamsDb.TeamJoinRequests.SingleAsync())
                .Status.Should().Be(TeamJoinRequestStatus.Pending);
        (await GoogleDb.GoogleSyncOutboxEvents.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        _systemTeamSync.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AssignToRoleAsync_ManagementRole_SetsTeamMemberRoleToCoordinator()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var mgmtRole = SeedRoleDefinition(team, "Coordinator", slotCount: 2, sortOrder: 0, isManagement: true);
        var member = SeedMember(team, user);
        await SaveAllAsync();

        await _service.As(_caller, admin.Id).AssignToRoleAsync(mgmtRole.Id, user.Id);

        ClearAllTrackers();

        var memberInDb = await TeamsDb.TeamMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == member.Id);
        memberInDb!.Role.Should().Be(TeamMemberRole.Coordinator);
    }

    [HumansFact]
    public async Task UnassignFromRoleAsync_NonManagementRole_RemovesAssignment()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var role = SeedRoleDefinition(team, slotCount: 2, sortOrder: 1);
        var member = SeedMember(team, user);
        SeedSystemRole(role, member, slotIndex: 0);
        await SaveAllAsync();

        await _service.As(_caller, admin.Id).UnassignFromRoleAsync(role.Id, member.Id);

        var assignments = await TeamsDb.Set<TeamRoleAssignment>()
            .Where(a => a.TeamMemberId == member.Id)
            .ToListAsync();
        assignments.Should().BeEmpty();
    }

    [HumansFact]
    public async Task UnassignFromRoleAsync_OnlyManagementAssignment_DemotesToMember()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var mgmtRole = SeedRoleDefinition(team, "Coordinator", slotCount: 2, sortOrder: 0, isManagement: true);
        var member = SeedMember(team, user, TeamMemberRole.Coordinator);
        SeedSystemRole(mgmtRole, member, slotIndex: 0);
        await SaveAllAsync();

        await _service.As(_caller, admin.Id).UnassignFromRoleAsync(mgmtRole.Id, member.Id);

        ClearAllTrackers();

        var memberInDb = await TeamsDb.TeamMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == member.Id);
        memberInDb!.Role.Should().Be(TeamMemberRole.Member);
    }

    [HumansFact]
    public async Task UnassignFromRoleAsync_MultipleManagementAssignments_KeepsCoordinatorRole()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team1 = SeedTeam("Team A");
        var team2 = SeedTeam("Team B");
        var user = SeedUser("User");
        var mgmtRole1 = SeedRoleDefinition(team1, "Coordinator", slotCount: 2, sortOrder: 0, isManagement: true);
        var mgmtRole2 = SeedRoleDefinition(team2, "Coordinator", slotCount: 2, sortOrder: 0, isManagement: true);
        var member1 = SeedMember(team1, user, TeamMemberRole.Coordinator);
        var member2 = SeedMember(team2, user, TeamMemberRole.Coordinator);
        SeedSystemRole(mgmtRole1, member1, slotIndex: 0);
        SeedSystemRole(mgmtRole2, member2, slotIndex: 0);
        await SaveAllAsync();

        await _service.As(_caller, admin.Id).UnassignFromRoleAsync(mgmtRole1.Id, member1.Id);

        ClearAllTrackers();

        // member1's Role demotes because the demotion check uses TeamMemberId,
        // and member1 and member2 are different TeamMember entities.
        // member1 has no other management assignments → demotes.
        var member1InDb = await TeamsDb.TeamMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == member1.Id);
        member1InDb!.Role.Should().Be(TeamMemberRole.Member);

        var member2InDb = await TeamsDb.TeamMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == member2.Id);
        member2InDb!.Role.Should().Be(TeamMemberRole.Coordinator);
    }

    [HumansFact]
    public async Task LeaveTeamAsync_CleansUpRoleAssignments()
    {
        var admin = SeedUser("Admin");
        SeedAdminRole(admin);
        var team = SeedTeam("Test Team");
        var user = SeedUser("User");
        var role = SeedRoleDefinition(team, slotCount: 2, sortOrder: 1);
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

    private TeamMember SeedMember(Team team, User user, TeamMemberRole role = TeamMemberRole.Member)
    {
        var member = new TeamMember
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            UserId = user.Id,
            Role = role,
            JoinedAt = Clock.GetCurrentInstant()
        };
        TeamsDb.TeamMembers.Add(member);
        return member;
    }

    private TeamRoleDefinition SeedRoleDefinition(Team team, string name = "Designer",
        int slotCount = 2, int sortOrder = 1, bool isManagement = false)
    {
        var definition = new TeamRoleDefinition
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            Name = name,
            SlotCount = slotCount,
            IsManagement = isManagement,
            Priorities = Enumerable.Range(0, slotCount)
                .Select(i => i == 0 ? SlotPriority.Critical : SlotPriority.Important)
                .ToList(),
            SortOrder = sortOrder,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant()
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
            CreatedByUserId = user.Id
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
            AssignedByUserId = member.UserId
        });
    }
}
