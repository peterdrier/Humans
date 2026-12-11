using Microsoft.Extensions.Localization;
using Humans.Base.Constants;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Enums;
using Humans.Base.Extensions;
using Humans.Teams.Contracts;
using Humans.Teams.Domain;
using Humans.Teams.Services;
using Humans.Teams.Tests.Infrastructure;
using Humans.Users.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NodaTime;
using Xunit;

namespace Humans.Teams.Tests.Services;

public sealed class CachingTeamServiceTests : TeamsTestHarness
{
    private readonly FakeCurrentUserContext _caller = new();
    private static readonly System.Reflection.PropertyInfo LegacyDisplayNameProperty =
        typeof(User).GetProperty("DisplayName")
        ?? throw new InvalidOperationException("User.DisplayName property missing.");

    private readonly ServiceProvider _serviceProvider;
    private readonly ISystemRoleService _systemRoleService;
    private readonly ITeamManagementService _innerTeamService;
    private readonly CachingTeamService _service;
    private readonly TeamPageService _pages;

    public CachingTeamServiceTests()
    {
        var userService = NewDbBackedUserService();

        _systemRoleService = Substitute.For<ISystemRoleService>();
        _systemRoleService
            .IsUserBoardMemberAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(false);
        _innerTeamService = Substitute.For<ITeamManagementService>();
        _innerTeamService.GetTeamSnapshotsAsync(Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var teams = await _innerTeamService.GetTeamsAsync(call.Arg<CancellationToken>());
                return (IReadOnlyDictionary<Guid, TeamReadSnapshot>)teams.ToDictionary(pair => pair.Key, pair => new TeamReadSnapshot(
                    pair.Value, pair.Value.Members.Select(member => new TeamMemberReference(
                        member.TeamMemberId, member.UserId, member.Role, member.JoinedAt)).ToList()));
            });
        _innerTeamService.ResolveTeamMembersAsync(
                Arg.Any<IReadOnlyDictionary<Guid, TeamReadSnapshot>>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyDictionary<Guid, TeamInfo>>(
                call.Arg<IReadOnlyDictionary<Guid, TeamReadSnapshot>>()
                    .ToDictionary(pair => pair.Key, pair => pair.Value.Team)));
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => BuildTeamInfosAsync());

        var services = new ServiceCollection();
        services.AddSingleton(userService);
        services.AddSingleton(userService);
        services.AddSingleton(_systemRoleService);
        services.AddKeyedScoped<ITeamManagementService>(
            CachingTeamService.InnerServiceKey,
            (_, _) => _innerTeamService);
        _serviceProvider = services.BuildServiceProvider();

        _service = new CachingTeamService(
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CachingTeamService>.Instance, Substitute.For<IStringLocalizer<TeamsResource>>().AddFormatting());
        _pages = new TeamPageService(
            _service,
            Substitute.For<Humans.Google.Contracts.ITeamResourceService>(),
            _systemRoleService,
            TestTeamPermissions.Create(_systemRoleService, () => _service, _caller),
            TestViewers.WithProfiles(),
            _caller,
            Infrastructure.TestRoles.With());
    }

    [HumansFact]
    public async Task EraseForUserAsync_ErasesThroughInnerAndEvictsTeamGraph()
    {
        var userId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>
        {
            [teamId] = MakeTeam(teamId, "Kitchen", parentTeamId: null, isActive: true,
                members: [MakeMember(userId, TeamMemberRole.Member)]),
        });
        (await _service.GetUserTeamMembershipsAsync(userId))
            .Should().HaveCount(1);
        // The inner erase ends the membership in the database.
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>
        {
            [teamId] = MakeTeam(teamId, "Kitchen", parentTeamId: null, isActive: true),
        });

        await _service.EraseForUserAsync(userId, CancellationToken.None);

        await _innerTeamService.Received(1).EraseForUserAsync(userId, Arg.Any<CancellationToken>());
        (await _service.GetUserTeamMembershipsAsync(userId))
            .Should().BeEmpty();
    }

    [HumansFact]
    public async Task EraseForUserAsync_InnerThrows_StillEvictsTeamGraph()
    {
        var userId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>
        {
            [teamId] = MakeTeam(teamId, "Kitchen", parentTeamId: null, isActive: true,
                members: [MakeMember(userId, TeamMemberRole.Member)]),
        });
        (await _service.GetUserTeamMembershipsAsync(userId))
            .Should().HaveCount(1);
        // Memberships ended and committed before a later erase step failed.
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>
        {
            [teamId] = MakeTeam(teamId, "Kitchen", parentTeamId: null, isActive: true),
        });
        _innerTeamService.EraseForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("boom")));

        var act = () => _service.EraseForUserAsync(userId, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await _service.GetUserTeamMembershipsAsync(userId))
            .Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetEffectiveBudgetCoordinatorTeamIdsAsync_IncludesDepartmentAndActiveChildren_ForDirectCoordinator()
    {
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var activeChildId = Guid.NewGuid();
        var inactiveChildId = Guid.NewGuid();

        var teams = new Dictionary<Guid, TeamInfo>
        {
            [deptId] = MakeTeam(
                deptId, "Kitchen", parentTeamId: null, isActive: true,
                members: [MakeMember(userId, TeamMemberRole.Coordinator)]),
            [activeChildId] = MakeTeam(
                activeChildId, "Prep", parentTeamId: deptId, isActive: true),
            [inactiveChildId] = MakeTeam(
                inactiveChildId, "Retired Sub-team", parentTeamId: deptId, isActive: false),
        };
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(teams);

        var result = await _service.GetEffectiveBudgetCoordinatorTeamIdsAsync(userId);

        result.Should().BeEquivalentTo(new[] { deptId, activeChildId });
    }

    [HumansFact]
    public async Task GetEffectiveBudgetCoordinatorTeamIdsAsync_IncludesDepartment_ForManagementRoleHolder()
    {
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        var teams = new Dictionary<Guid, TeamInfo>
        {
            [deptId] = MakeTeam(
                deptId, "Logistics", parentTeamId: null, isActive: true,
                managementRoleHolderUserIds: new HashSet<Guid> { userId }),
        };
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(teams);

        var result = await _service.GetEffectiveBudgetCoordinatorTeamIdsAsync(userId);

        result.Should().BeEquivalentTo(new[] { deptId });
    }

    [HumansFact]
    public async Task GetHoldingsAsync_OldManagementHolder_HoldsTeam()
    {
        var coordinator = Guid.NewGuid();
        var manager = Guid.NewGuid();
        var member = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>
        {
            [teamId] = MakeTeam(teamId, "Kitchen", parentTeamId: null, isActive: true,
                members: [MakeMember(coordinator, TeamMemberRole.Coordinator), MakeMember(member, TeamMemberRole.Member)],
                managementRoleHolderUserIds: new HashSet<Guid> { manager }),
        });

        (await _service.GetHoldingsAsync()).Should().ContainSingle()
            .Which.Should().Match<Humans.Permissions.Contracts.Holding>(h =>
                h.UserId == manager
                && h.Owner == new Humans.Base.Authorization.Owner(TeamOwner.Kind, teamId)
                && h.IsCoordinator
                && h.Source == "Old team role");
    }

    [HumansFact]
    public async Task GetEffectiveBudgetCoordinatorTeamIdsAsync_ExcludesChildTeamCoordinatorship_OnlyDepartmentsQualify()
    {
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var childId = Guid.NewGuid();

        // User is a coordinator of a CHILD team (which has a parent), not a department.
        var teams = new Dictionary<Guid, TeamInfo>
        {
            [deptId] = MakeTeam(deptId, "Site Ops", parentTeamId: null, isActive: true),
            [childId] = MakeTeam(
                childId, "Fences", parentTeamId: deptId, isActive: true,
                members: [MakeMember(userId, TeamMemberRole.Coordinator)]),
        };
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(teams);

        var result = await _service.GetEffectiveBudgetCoordinatorTeamIdsAsync(userId);

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetEffectiveBudgetCoordinatorTeamIdsAsync_ReturnsEmpty_ForNonCoordinatorMember()
    {
        var userId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        var teams = new Dictionary<Guid, TeamInfo>
        {
            [deptId] = MakeTeam(
                deptId, "Kitchen", parentTeamId: null, isActive: true,
                members: [MakeMember(userId, TeamMemberRole.Member)]),
        };
        _innerTeamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(teams);

        var result = await _service.GetEffectiveBudgetCoordinatorTeamIdsAsync(userId);

        result.Should().BeEmpty();
    }

    private static TeamInfo MakeTeam(
        Guid id,
        string name,
        Guid? parentTeamId,
        bool isActive,
        List<TeamMemberInfo>? members = null,
        IReadOnlySet<Guid>? managementRoleHolderUserIds = null) =>
        new(
            id, name, null, name.ToLowerInvariant().Replace(' ', '-'),
            IsActive: isActive, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
            RequiresApproval: false, IsPublicPage: false, IsHidden: false,
            IsPromotedToDirectory: false, CreatedAt: Instant.MinValue,
            Members: members ?? [],
            ParentTeamId: parentTeamId,
            ManagementRoleHolderUserIds: managementRoleHolderUserIds);

    private static TeamMemberInfo MakeMember(Guid userId, TeamMemberRole role) =>
        new(
            TeamMemberId: Guid.NewGuid(),
            UserId: userId,
            DisplayName: "Member",
            Email: null,
            Role: role,
            JoinedAt: Instant.MinValue);

    [HumansFact]
    public async Task GetTeamDirectoryAsync_ReusesTheCanonicalSnapshotAcrossReads()
    {
        var team = SeedTeam("Public department");
        team.IsPublicPage = true;
        await SaveAllAsync();

        var first = await _pages.As(_caller, null).GetTeamDirectoryAsync();
        var second = await _pages.As(_caller, null).GetTeamDirectoryAsync();

        first.IsAuthenticated.Should().BeFalse();
        first.Departments.Should().ContainSingle().Which.Name.Should().Be(team.Name);
        second.Departments.Should().BeEquivalentTo(first.Departments);
        await _innerTeamService.Received(1).GetTeamsAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_InactiveDirectCoordinator_ReturnsFalse()
    {
        var user = SeedUser();
        var inactiveTeam = SeedTeam("Inactive", isActive: false);
        SeedTeamMember(inactiveTeam.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(inactiveTeam.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task IsUserCoordinatorOfTeamAsync_InactiveParentCoordinator_DoesNotGrantChildAccess()
    {
        var user = SeedUser();
        var inactiveParent = SeedTeam("Inactive Parent", isActive: false);
        var child = SeedTeam("Child");
        child.ParentTeamId = inactiveParent.Id;
        SeedTeamMember(inactiveParent.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        var result = await _service.IsUserCoordinatorOfTeamAsync(child.Id, user.Id);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetTeamAsync_IncludesCanonicalUserEmail()
    {
        var user = SeedUser("Alice");
        user.Email = null;
        Db.UserEmails.Add(new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Email = "alice@example.test",
            IsVerified = true,
            IsPrimary = true,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant()
        });
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.GetTeamAsync(team.Id);

        var member = result!.Members.Should().ContainSingle().Subject;
        member.Email.Should().Be("alice@example.test");
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_AfterWarmup_ReturnsAllActiveMemberships()
    {
        var user = SeedUser("Alice");
        var team1 = SeedTeam("Alpha");
        var team2 = SeedTeam("Beta");
        SeedTeamMember(team1.Id, user.Id);
        SeedTeamMember(team2.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();

        var result = await _service.GetUserTeamMembershipsAsync(user.Id);

        result.Should().HaveCount(2);
        result.Should().Contain(m => m.TeamId == team1.Id && m.Role == TeamMemberRole.Member);
        result.Should().Contain(m => m.TeamId == team2.Id && m.Role == TeamMemberRole.Coordinator);
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_LeftMemberships_ExcludedFromInverseIndex()
    {
        var user = SeedUser("Alice");
        var team = SeedTeam("Alpha");
        var member = SeedTeamMember(team.Id, user.Id);
        member.LeftAt = Clock.GetCurrentInstant();
        await SaveAllAsync();

        var result = await _service.GetUserTeamMembershipsAsync(user.Id);

        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_ChildMembership_UsesChildIdentity()
    {
        var user = SeedUser("Alice");
        var parent = SeedTeam("Comms");
        var child = SeedTeam("Logo");
        child.ParentTeamId = parent.Id;
        SeedTeamMember(child.Id, user.Id);
        await SaveAllAsync();

        var result = await _service.GetUserTeamMembershipsAsync(user.Id);

        var membership = result.Should().ContainSingle().Subject;
        membership.TeamId.Should().Be(child.Id);
        membership.TeamName.Should().Be("Logo");
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_AfterMutationInvalidation_ReflectsNewState()
    {
        var user = SeedUser("Alice");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var before = await _service.GetUserTeamMembershipsAsync(user.Id);
        before.Should().HaveCount(1);

        // New membership written outside the decorator: clearing simulates the
        // real path where mutation methods clear the read model.
        var team2 = SeedTeam("Beta");
        SeedTeamMember(team2.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();
        _service.InvalidateActiveTeamsCache();

        var after = await _service.GetUserTeamMembershipsAsync(user.Id);
        after.Should().HaveCount(2);
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_ForwardAndInverseIndexAgreeAfterWarmup()
    {
        // Seed several users across overlapping teams; verify the inverse map
        // contains exactly the team IDs derivable from the forward map.
        var alice = SeedUser("Alice");
        var bob = SeedUser("Bob");
        var carol = SeedUser("Carol");
        var t1 = SeedTeam("Alpha");
        var t2 = SeedTeam("Beta");
        var t3 = SeedTeam("Gamma");
        SeedTeamMember(t1.Id, alice.Id);
        SeedTeamMember(t1.Id, bob.Id);
        SeedTeamMember(t2.Id, alice.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(t3.Id, carol.Id);
        await SaveAllAsync();

        var aliceTeams = (await _service.GetUserTeamMembershipsAsync(alice.Id))
            .Select(m => m.TeamId).ToHashSet();
        var bobTeams = (await _service.GetUserTeamMembershipsAsync(bob.Id))
            .Select(m => m.TeamId).ToHashSet();
        var carolTeams = (await _service.GetUserTeamMembershipsAsync(carol.Id))
            .Select(m => m.TeamId).ToHashSet();

        aliceTeams.Should().BeEquivalentTo([t1.Id, t2.Id]);
        bobTeams.Should().BeEquivalentTo([t1.Id]);
        carolTeams.Should().BeEquivalentTo([t3.Id]);
    }

    [HumansTheory]
    [InlineData(true, SystemTeamType.None, true)]
    [InlineData(true, SystemTeamType.Volunteers, false)]
    [InlineData(true, SystemTeamType.Board, true)]
    [InlineData(false, SystemTeamType.None, false)]
    public async Task GetUserTeamsAsync_CachedReadCarriesTeamFactsForProfileProjection(bool active, SystemTeamType type, bool expected)
    {
        var user = SeedUser("Alice");
        var team = SeedTeam("Alpha", type, isActive: active);
        team.IsHidden = true;
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        var membership = (await _service.GetUserTeamMembershipsAsync(user.Id)).Single();

        membership.TeamName.Should().Be("Alpha");
        membership.IsActive.Should().Be(active);
        membership.IsHidden.Should().BeTrue();
        membership.SystemTeamType.Should().Be(type);
        membership.IsProfileMembership.Should().Be(expected);
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_WarmCache_DoesNotCallInnerService()
    {
        var user = SeedUser("Alice");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();

        await _service.GetUserTeamMembershipsAsync(user.Id);

        // The inner ITeamManagementService is an unconfigured NSubstitute mock; if the
        // warm-cache path served from the index, no method on it is invoked.
        var inner = _serviceProvider.GetRequiredKeyedService<ITeamManagementService>(
            CachingTeamService.InnerServiceKey);

        var second = await _service.GetUserTeamMembershipsAsync(user.Id);
        second.Should().HaveCount(1);

        await inner.DidNotReceive().GetUserTeamMembershipsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetUserTeamsAsync_UnknownUser_ReturnsEmptyWithoutInnerCall()
    {
        SeedTeam("Alpha");
        await SaveAllAsync();

        var result = await _service.GetUserTeamMembershipsAsync(Guid.NewGuid());

        result.Should().BeEmpty();
        var inner = _serviceProvider.GetRequiredKeyedService<ITeamManagementService>(
            CachingTeamService.InnerServiceKey);
        await inner.DidNotReceive().GetUserTeamMembershipsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Board)]
    [InlineData(TeamsRoles.TeamsAdmin)]
    public async Task MyTeams_HiddenMembershipNamesAndCounts_RequirePrivilegedRole(string? role)
    {
        var user = SeedUser("Coordinator");
        _systemRoleService.IsUserAdminAsync(user.Id, Arg.Any<CancellationToken>())
            .Returns(string.Equals(role, RoleNames.Admin, StringComparison.Ordinal));
        _systemRoleService.IsUserBoardMemberAsync(user.Id, Arg.Any<CancellationToken>())
            .Returns(string.Equals(role, RoleNames.Board, StringComparison.Ordinal));
        _systemRoleService.IsUserTeamsAdminAsync(user.Id, Arg.Any<CancellationToken>())
            .Returns(string.Equals(role, TeamsRoles.TeamsAdmin, StringComparison.Ordinal));
        var hiddenParent = SeedTeam("Private parent");
        hiddenParent.IsHidden = true;
        var publicChild = SeedTeam("Visible child");
        publicChild.ParentTeamId = hiddenParent.Id;
        var publicParent = SeedTeam("Visible parent");
        var hiddenChild = SeedTeam("Private child");
        hiddenChild.ParentTeamId = publicParent.Id;
        hiddenChild.IsHidden = true;
        foreach (var team in new[] { hiddenParent, publicChild, publicParent, hiddenChild })
            SeedTeamMember(team.Id, user.Id, TeamMemberRole.Coordinator);
        SeedJoinRequest(publicParent.Id, SeedUser("Public requester").Id);
        SeedJoinRequest(hiddenChild.Id, SeedUser("Private requester").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        var privileged = role is not null;
        result.Select(row => row.TeamSlug).Should().BeEquivalentTo(privileged
            ? new[] { hiddenParent.Slug, publicChild.Slug, publicParent.Slug, hiddenChild.Slug }
            : new[] { publicChild.Slug, publicParent.Slug });
        result.Single(row => string.Equals(row.TeamSlug, publicChild.Slug, StringComparison.Ordinal)).TeamName.Should().Be(privileged
            ? "Private parent - Visible child" : "Visible child");
        result.Single(row => string.Equals(row.TeamSlug, publicParent.Slug, StringComparison.Ordinal)).PendingRequestCount.Should().Be(privileged ? 2 : 1);
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_Coordinator_GetsPendingCountsForManageableNonSystemTeams()
    {
        var user = SeedUser("Coordinator");
        var managedTeam = SeedTeam("Alpha");
        var systemTeam = SeedTeam("Volunteers");
        systemTeam.SystemTeamType = SystemTeamType.Volunteers;
        SeedTeamMember(managedTeam.Id, user.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(systemTeam.Id, user.Id, TeamMemberRole.Coordinator);
        SeedJoinRequest(managedTeam.Id, SeedUser("Requester A").Id);
        SeedJoinRequest(systemTeam.Id, SeedUser("Requester B").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        result.Should().HaveCount(2);
        result.Single(m => string.Equals(m.TeamSlug, managedTeam.Slug, StringComparison.Ordinal)).PendingRequestCount.Should().Be(1);
        result.Single(m => string.Equals(m.TeamSlug, managedTeam.Slug, StringComparison.Ordinal)).CanLeave.Should().BeTrue();
        result.Single(m => string.Equals(m.TeamSlug, systemTeam.Slug, StringComparison.Ordinal)).PendingRequestCount.Should().Be(0);
        result.Single(m => string.Equals(m.TeamSlug, systemTeam.Slug, StringComparison.Ordinal)).CanLeave.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_BoardMember_GetsPendingCountsForRegularMemberships()
    {
        var user = SeedUser("Board Human");
        _systemRoleService
            .IsUserBoardMemberAsync(user.Id, Arg.Any<CancellationToken>())
            .Returns(true);
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        SeedJoinRequest(team.Id, SeedUser("Requester").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        result.Should().ContainSingle();
        result[0].Role.Should().Be(TeamMemberRole.Member);
        result[0].PendingRequestCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_Coordinator_AggregatesChildTeamPendingCounts()
    {
        var user = SeedUser("Department Coordinator");
        var department = SeedTeam("Department");
        var child = SeedTeam("Child");
        child.ParentTeamId = department.Id;
        SeedTeamMember(department.Id, user.Id, TeamMemberRole.Coordinator);
        SeedJoinRequest(department.Id, SeedUser("Direct Requester").Id);
        SeedJoinRequest(child.Id, SeedUser("Child Requester A").Id);
        SeedJoinRequest(child.Id, SeedUser("Child Requester B").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        var deptRow = result.Should().ContainSingle(m => string.Equals(m.TeamSlug, department.Slug, StringComparison.Ordinal)).Subject;
        deptRow.PendingRequestCount.Should().Be(3);
        deptRow.TeamName.Should().Be("Department");
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_InheritedCoordinator_GetsPendingCountForChildMembership()
    {
        // User coordinates the parent and is a regular Member on the child.
        // Per CanUserApproveRequestsForTeamAsync's parent-walk semantics, they
        // can manage the child team, so the child membership row must surface
        // its pending count.
        var user = SeedUser("Inherited Coordinator");
        var parent = SeedTeam("Parent");
        var child = SeedTeam("Child");
        child.ParentTeamId = parent.Id;
        SeedTeamMember(parent.Id, user.Id, TeamMemberRole.Coordinator);
        SeedTeamMember(child.Id, user.Id);
        SeedJoinRequest(child.Id, SeedUser("Child Requester").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        var childRow = result.Should().ContainSingle(m => string.Equals(m.TeamSlug, child.Slug, StringComparison.Ordinal)).Subject;
        childRow.Role.Should().Be(TeamMemberRole.Member);
        childRow.PendingRequestCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_NonCoordinatorNonBoard_DoesNotCountPending()
    {
        var user = SeedUser("Regular Member");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id);
        SeedJoinRequest(team.Id, SeedUser("Requester").Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        result.Should().ContainSingle();
        result[0].PendingRequestCount.Should().Be(0);
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_ChildTeamMembership_DisplayNameIsParentDashChild()
    {
        var user = SeedUser("Alice");
        var parent = SeedTeam("Comms");
        var child = SeedTeam("Logo");
        child.ParentTeamId = parent.Id;
        SeedTeamMember(child.Id, user.Id);
        await SaveAllAsync();

        var result = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();

        var row = result.Should().ContainSingle().Subject;
        row.TeamName.Should().Be("Comms - Logo");
    }

    [HumansFact]
    public async Task GetMyTeamMembershipsAsync_WarmCache_DoesNotCallInnerService()
    {
        var user = SeedUser("Alice");
        var team = SeedTeam("Alpha");
        SeedTeamMember(team.Id, user.Id, TeamMemberRole.Coordinator);
        SeedJoinRequest(team.Id, SeedUser("Requester").Id);
        await SaveAllAsync();

        // The page assembler warms the canonical snapshot through the decorator.
        var first = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();
        first.Should().ContainSingle();
        first[0].PendingRequestCount.Should().Be(1);

        var inner = _serviceProvider.GetRequiredKeyedService<ITeamManagementService>(
            CachingTeamService.InnerServiceKey);

        // A second page read must reuse the warmed snapshot.
        var second = await _pages.As(_caller, user.Id).GetMyTeamMembershipsAsync();
        second.Should().ContainSingle();

        await inner.Received(1).GetTeamsAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task JoinTeam_DefaultResult_InvalidatesCache()
    {
        var team = SeedTeam("Alpha");
        await SaveAllAsync();

        await _service.GetTeamAsync(team.Id);
        var before = _service.BulkInvalidations;

        // An unconfigured inner mock can return no result; invalidation must still run.
        await _service.As(_caller, Guid.NewGuid()).JoinTeamAsync(team.Id, null);

        _service.BulkInvalidations.Should().BeGreaterThan(before);
    }

    [HumansFact]
    public async Task UpdateTeamPageContentAsync_FailedResult_InvalidatesCache()
    {
        // The inner service reports a post-commit dependency failure as a failed
        // result, so a failure cannot prove the cached team is unchanged.
        var team = SeedTeam("Alpha");
        await SaveAllAsync();
        await _service.GetTeamAsync(team.Id);
        var before = _service.BulkInvalidations;
        _innerTeamService.UpdateTeamPageContentAsync(
                team.Id, null, Arg.Any<IReadOnlyList<TeamPageCallToActionInput>>(), false, false, Arg.Any<CancellationToken>())
            .Returns(new TeamPageUpdateResult(false, null));

        await _service.As(_caller, Guid.NewGuid()).UpdateTeamPageContentAsync(team.Id, null, [], false, false);

        _service.BulkInvalidations.Should().BeGreaterThan(before);
    }

    [HumansTheory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task FailedMembershipWrite_RebuildsTeamAndUserIndexes(bool joining, bool cancelled)
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser("Coordinator");
        var member = joining ? null : SeedTeamMember(team.Id, user.Id);
        await SaveAllAsync();
        await _service.GetUserTeamMembershipsAsync(user.Id);
        (await _service.IsUserCoordinatorOfTeamAsync(team.Id, user.Id)).Should().BeFalse();

        Exception failure = cancelled
            ? new OperationCanceledException()
            : new InvalidOperationException("Post-write dependency failed");
        async Task PersistThenFailAsync()
        {
            if (member is null)
                SeedTeamMember(team.Id, user.Id, TeamMemberRole.Coordinator);
            else
                member.Role = TeamMemberRole.Coordinator;
            await SaveAllAsync();
            throw failure;
        }

        Func<Task> write;
        if (joining)
        {
            _innerTeamService.As(_caller, user.Id).JoinTeamAsync(team.Id, null)
                .Returns(async _ => { await PersistThenFailAsync(); return default!; });
            write = () => _service.As(_caller, user.Id).JoinTeamAsync(team.Id, null);
        }
        else
        {
            _innerTeamService.SetMemberRoleAsync(team.Id, user.Id, TeamMemberRole.Coordinator, user.Id)
                .Returns(_ => PersistThenFailAsync());
            write = () => _service.SetMemberRoleAsync(team.Id, user.Id, TeamMemberRole.Coordinator, user.Id);
        }

        (await write.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
        (await _service.IsUserCoordinatorOfTeamAsync(team.Id, user.Id)).Should().BeTrue();
        var memberships = await _service.GetUserTeamMembershipsAsync(user.Id);
        memberships.Should().ContainSingle().Which.Role.Should().Be(TeamMemberRole.Coordinator);
    }

    [HumansFact]
    public async Task FailedRevocation_RemovesCachedCoordinatorAccessAndMembership()
    {
        var team = SeedTeam("Alpha");
        var user = SeedUser("Former coordinator");
        var member = SeedTeamMember(team.Id, user.Id, TeamMemberRole.Coordinator);
        await SaveAllAsync();
        (await _service.IsUserCoordinatorOfTeamAsync(team.Id, user.Id)).Should().BeTrue();
        (await _service.GetUserTeamMembershipsAsync(user.Id)).Should().ContainSingle();

        var failure = new InvalidOperationException("Post-write dependency failed");
        _innerTeamService.RevokeAllMembershipsAsync(user.Id).Returns(async _ =>
        {
            TeamsDb.TeamMembers.Remove(member);
            await SaveAllAsync();
            return await Task.FromException<int>(failure);
        });

        Func<Task> revoke = () => _service.RevokeAllMembershipsAsync(user.Id);
        (await revoke.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        (await _service.IsUserCoordinatorOfTeamAsync(team.Id, user.Id)).Should().BeFalse();
        (await _service.GetUserTeamMembershipsAsync(user.Id)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task WarmAllAsync_PopulatesTeamInfoPendingRequestCount()
    {
        var team = SeedTeam("Alpha");
        SeedJoinRequest(team.Id, SeedUser("Requester A").Id);
        SeedJoinRequest(team.Id, SeedUser("Requester B").Id);
        await SaveAllAsync();

        var info = await _service.GetTeamAsync(team.Id);

        info.Should().NotBeNull();
        info.PendingRequestCount.Should().Be(2);
    }

    [HumansFact]
    public async Task SearchAsync_ServesFromCache_MatchesByName_ExcludesHidden()
    {
        SeedTeam("Kitchen");
        var hidden = SeedTeam("Kitchenette");
        hidden.IsHidden = true;
        SeedTeam("Gate");
        await SaveAllAsync();

        var results = await _service.SearchAsync("kitchen", int.MaxValue);

        // Cache-served name match: case-insensitive, hidden teams excluded, non-matches dropped.
        results.Select(r => r.Name).Should().ContainSingle().Which.Should().Be("Kitchen");

        // Search must never reach the inner (DB-backed) service.
        await _innerTeamService.DidNotReceive().SearchAsync(
            Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SearchAsync_HiddenTeamId_ReturnsNothing()
    {
        var hidden = SeedTeam("Kitchenette");
        hidden.IsHidden = true;
        await SaveAllAsync();

        var results = await _service.SearchAsync(hidden.Id.ToString(), int.MaxValue);

        results.Should().BeEmpty();
    }

    [HumansFact]
    public async Task PageSearchAsync_HiddenTeamIdForMember_ReturnsNothing()
    {
        var hidden = SeedTeam("Kitchenette");
        hidden.IsHidden = true;
        await SaveAllAsync();

        var results = await _pages.As(_caller, Guid.NewGuid()).SearchAsync(hidden.Id.ToString());

        results.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Board)]
    [InlineData(TeamsRoles.TeamsAdmin)]
    public async Task PageSearchAsync_HiddenTeamIdForPrivilegedViewer_ResolvesTeam(string role)
    {
        var hidden = SeedTeam("Kitchenette");
        hidden.IsHidden = true;
        await SaveAllAsync();
        var viewerId = Guid.NewGuid();
        _systemRoleService.IsUserAdminAsync(viewerId, Arg.Any<CancellationToken>())
            .Returns(string.Equals(role, RoleNames.Admin, StringComparison.Ordinal));
        _systemRoleService.IsUserBoardMemberAsync(viewerId, Arg.Any<CancellationToken>())
            .Returns(string.Equals(role, RoleNames.Board, StringComparison.Ordinal));
        _systemRoleService.IsUserTeamsAdminAsync(viewerId, Arg.Any<CancellationToken>())
            .Returns(string.Equals(role, TeamsRoles.TeamsAdmin, StringComparison.Ordinal));

        var results = await _pages.As(_caller, viewerId).SearchAsync(hidden.Id.ToString());

        var hit = results.Should().ContainSingle().Subject;
        hit.TeamId.Should().Be(hidden.Id);
        hit.Score.Should().Be(StringSearchExtensions.ExactNameScore);
    }

    [HumansFact]
    public async Task SearchAsync_LimitKeepsTheHighestScoringMatch()
    {
        SeedTeam("A Kitchen");
        SeedTeam("Kitchen Crew");
        var exact = SeedTeam("Kitchen");
        await SaveAllAsync();

        var results = await _service.SearchAsync("Kitchen", 1);

        results.Should().ContainSingle().Which.TeamId.Should().Be(exact.Id);
    }

    [HumansFact]
    public async Task SearchAsync_ScoresItsOwnHits_ExactThenPrefixThenContains()
    {
        // Scoring belongs to the section, not the global-search orchestrator.
        SeedTeam("Kitchen");
        SeedTeam("Kitchen Crew");
        SeedTeam("Main Kitchen");
        await SaveAllAsync();

        var results = await _service.SearchAsync("Kitchen", int.MaxValue);

        results.Should().BeEquivalentTo(new[]
        {
            new { Name = "Kitchen", Score = StringSearchExtensions.ExactNameScore },
            new { Name = "Kitchen Crew", Score = StringSearchExtensions.PrefixNameScore },
            new { Name = "Main Kitchen", Score = StringSearchExtensions.ContainsNameScore },
        });
    }

    [HumansFact]
    public async Task GetTeamDetailAsync_HiddenTeam_NonPrivilegedViewer_ReturnsNull()
    {
        // Destination-page enforcement for the ruling above. TeamController.Details turns this
        // null into NotFound(), so pasting a hidden team's GUID into /Search buys the caller a
        // link and a 404 — never the page.
        var viewer = SeedUser("Plain Human");
        var hidden = SeedTeam("Kitchenette");
        hidden.IsHidden = true;
        await SaveAllAsync();

        var detail = await _pages.As(_caller, viewer.Id).GetTeamDetailAsync(
            hidden.Slug);

        detail.Should().BeNull();
    }

    [HumansFact]
    public async Task GetTeamDetailAsync_HiddenTeam_AnonymousViewer_ReturnsNull()
    {
        var hidden = SeedTeam("Kitchenette");
        hidden.IsHidden = true;
        hidden.IsPublicPage = true;
        await SaveAllAsync();

        var detail = await _pages.As(_caller, null).GetTeamDetailAsync(
            hidden.Slug);

        detail.Should().BeNull();
    }

    [HumansFact]
    public async Task GetTeamDetailAsync_HiddenTeam_TeamsAdmin_ReturnsTheDetail()
    {
        var admin = SeedUser("Teams Admin");
        var hidden = SeedTeam("Kitchenette");
        hidden.IsHidden = true;
        await SaveAllAsync();
        _systemRoleService.IsUserTeamsAdminAsync(admin.Id, Arg.Any<CancellationToken>())
            .Returns(true);
        _innerTeamService.GetPendingRequestsForTeamAsync(hidden.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TeamJoinRequestSnapshot>>([]));

        var detail = await _pages.As(_caller, admin.Id).GetTeamDetailAsync(
            hidden.Slug);

        detail.Should().NotBeNull();
        detail.Team.DisplayName.Should().Be("Kitchenette");
    }

    private void SeedJoinRequest(Guid teamId, Guid userId)
    {
        var request = new TeamJoinRequest
        {
            Id = Guid.NewGuid(),
            TeamId = teamId,
            UserId = userId,
            Status = TeamJoinRequestStatus.Pending,
            RequestedAt = Clock.GetCurrentInstant()
        };
        TeamsDb.TeamJoinRequests.Add(request);
    }

    private async Task<IReadOnlyDictionary<Guid, TeamInfo>> BuildTeamInfosAsync()
    {
        var teams = await TeamsDb.Teams.AsNoTracking()
            .Include(t => t.Members.Where(m => m.LeftAt == null))
            .ToListAsync();
        var userIds = teams
            .SelectMany(t => t.Members.Select(m => m.UserId))
            .Distinct()
            .ToList();
        var users = userIds.Count == 0
            ? new Dictionary<Guid, User>()
            : await Db.Users.AsNoTracking()
                .Include(u => u.UserEmails)
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id);
        var childIdsByParent = teams
            .Where(t => t.ParentTeamId.HasValue)
            .GroupBy(t => t.ParentTeamId!.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(t => t.Id).ToList());
        var pendingRows = await TeamsDb.TeamJoinRequests.AsNoTracking()
            .Where(r => r.Status == TeamJoinRequestStatus.Pending)
            .ToListAsync();
        var pendingCounts = pendingRows
            .GroupBy(r => r.TeamId)
            .ToDictionary(g => g.Key, g => g.Count());

        return teams.ToDictionary(
            t => t.Id,
            t => new TeamInfo(
                t.Id,
                t.Name,
                t.Description,
                t.Slug,
                t.IsActive,
                t.IsSystemTeam,
                t.SystemTeamType,
                t.RequiresApproval,
                t.IsPublicPage,
                t.IsHidden,
                t.IsPromotedToDirectory,
                t.CreatedAt,
                t.Members
                    .Where(m => m.LeftAt is null)
                    .Select(m =>
                    {
                        users.TryGetValue(m.UserId, out var user);
                        var email = user?.UserEmails.FirstOrDefault(e => e.IsPrimary)?.Email ?? user?.Email;
                        return new TeamMemberInfo(
                            m.Id,
                            m.UserId,
                            user is null ? string.Empty : LegacyDisplayName(user),
                            email,
                            m.Role,
                            m.JoinedAt);
                    })
                    .ToList(),
                ParentTeamId: t.ParentTeamId,
                GoogleGroupPrefix: t.GoogleGroupPrefix,
                HasBudget: t.HasBudget,
                IsSensitive: t.IsSensitive,
                CustomSlug: t.CustomSlug,
                ChildTeamIds: childIdsByParent.TryGetValue(t.Id, out var childIds) ? childIds : null,
                ShowCoordinatorsOnPublicPage: t.ShowCoordinatorsOnPublicPage,
                PageContent: t.PageContent,
                CallsToAction: t.CallsToAction,
                PageContentUpdatedAt: t.PageContentUpdatedAt,
                PageContentUpdatedByUserId: t.PageContentUpdatedByUserId,
                PendingRequestCount: pendingCounts.TryGetValue(t.Id, out var pending) ? pending : 0));
    }

    private static string LegacyDisplayName(User user) =>
        (string?)LegacyDisplayNameProperty.GetValue(user) ?? string.Empty;

    public override void Dispose()
    {
        _serviceProvider.Dispose();
        base.Dispose();
    }
}
