using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Permissions.Services;
using Microsoft.Extensions.Localization;
using NSubstitute;
using Xunit;

namespace Humans.Permissions.Tests;

public sealed class PermissionServiceTests
{
    private const string Team = "Team";

    private static readonly Permission ShiftsManage = new(
        "Shifts.Manage", "Manage shifts", "Create and edit rotas", [Team], TopLevelOnly: false, AdminRoles: ["ShiftsAdmin"], typeof(PermissionServiceTests));

    private static readonly Permission TeamsManage = new(
        "Teams.Manage", "Manage the team", "Manage members and settings", [Team], TopLevelOnly: false, AdminRoles: ["TeamsAdmin"], typeof(PermissionServiceTests));

    private static readonly Permission BudgetEdit = new(
        "Budget.Manage", "Edit the budget", "Edit department budgets", [Team], TopLevelOnly: true, AdminRoles: ["FinanceAdmin"], typeof(PermissionServiceTests));

    private static readonly Permission ShiftsView = new(
        "Shifts.View", "See shifts", "See the rotas", [Team], TopLevelOnly: false, AdminRoles: [], typeof(PermissionServiceTests));

    private static readonly Permission BudgetView = new(
        "Budget.View", "See the budget", "See department budgets", [Team], TopLevelOnly: false, AdminRoles: [], typeof(PermissionServiceTests));

    private static readonly Permission EarlyEntryManage = new(
        "EarlyEntry.Manage", "Manage early entry", "Grant early entry", [Team], TopLevelOnly: false, AdminRoles: ["TeamsAdmin"], typeof(PermissionServiceTests));

    private static readonly Permission Roster = new(
        "EarlyEntry.View", "See the roster", "Everyone arriving early", [], TopLevelOnly: false, AdminRoles: [RoleNames.Board], typeof(PermissionServiceTests));

    // Production (department) > Cantina, Power (projects), Retired (closed project). Art is another department.
    private static readonly Guid Production = Guid.NewGuid();
    private static readonly Guid Cantina = Guid.NewGuid();
    private static readonly Guid Power = Guid.NewGuid();
    private static readonly Guid Retired = Guid.NewGuid();
    private static readonly Guid Art = Guid.NewGuid();
    private static readonly Guid Closed = Guid.NewGuid();
    private static readonly Guid SystemTeam = Guid.NewGuid();
    private static readonly Guid Unknown = Guid.NewGuid();

    private static readonly OwnerNode[] Tree =
    [
        new(Production, null, IsActive: true, IsSystem: false),
        new(Cantina, Production, IsActive: true, IsSystem: false),
        new(Power, Production, IsActive: true, IsSystem: false),
        new(Retired, Production, IsActive: false, IsSystem: false),
        new(Art, null, IsActive: true, IsSystem: false),
        new(Closed, null, IsActive: false, IsSystem: false),
        new(SystemTeam, null, IsActive: true, IsSystem: true),
    ];

    private static readonly Dictionary<Guid, EntityName> Names = new()
    {
        [Production] = new("Production", "production"),
        [Cantina] = new("Cantina", "cantina"),
        [Power] = new("Power", "power"),
        [Retired] = new("Retired", "retired"),
        [Art] = new("Art", "art"),
        [Closed] = new("Closed", "closed"),
        [SystemTeam] = new("Volunteers", "volunteers"),
    };

    private readonly Guid _userId = Guid.NewGuid();
    public static TheoryData<string, string, string, bool> Cases => new()
    {
        // holding, permission, target, expected
        { "coordinator:Production", "Shifts.Manage", "Production", true },
        { "coordinator:Production", "Shifts.Manage", "Cantina", true },
        { "coordinator:Production", "Shifts.Manage", "Art", false },
        { "coordinator:Cantina", "Shifts.Manage", "Cantina", true },
        { "coordinator:Cantina", "Shifts.Manage", "Production", false },
        { "coordinator:Cantina", "Shifts.Manage", "Power", false },
        { "Shifts.Manage:Cantina", "Shifts.Manage", "Cantina", true },
        { "Shifts.Manage:Cantina", "Teams.Manage", "Cantina", false },
        { "coordinator:Production", "Budget.Manage", "Cantina", true },
        { "coordinator:Cantina", "Budget.Manage", "Cantina", false },
        { "coordinator:Closed", "Shifts.Manage", "Closed", false },
        { "coordinator:SystemTeam", "Shifts.Manage", "SystemTeam", false },
        { "none", "Shifts.Manage", "Cantina", false },
        { "role:ShiftsAdmin", "Shifts.Manage", "Art", true },
        { "role:ShiftsAdmin", "Teams.Manage", "Art", false },
        { "role:TeamsAdmin", "Budget.Manage", "Production", false },
        { "role:Admin", "Budget.Manage", "Cantina", true },
        { "role:Admin", "Shifts.Manage", "Closed", true },
        { "role:Admin", "Shifts.Manage", "Unknown", false },
        { "coordinator:Production", "Shifts.Manage", "Retired", false },
        { "Budget.Manage:Cantina", "Budget.Manage", "Cantina", false },
        { "everywhere:Shifts.Manage", "Shifts.Manage", "Art", true },
        { "everywhere:Shifts.Manage", "Shifts.Manage", "Closed", true },
        { "everywhere:Shifts.Manage", "Teams.Manage", "Art", false },
        { "everywhere:Budget.Manage", "Budget.Manage", "Cantina", true },
        { "everywhere:Shifts.Manage", "Shifts.Manage", "Unknown", false },
        { "role:Board", "EarlyEntry.View", "Cantina", false },
        // The ladder: Manage includes View on the same noun, wherever Manage itself counts.
        { "Shifts.Manage:Cantina", "Shifts.View", "Cantina", true },
        { "Shifts.Manage:Production", "Shifts.View", "Cantina", true },
        { "Shifts.Manage:Cantina", "Shifts.View", "Power", false },
        { "Shifts.View:Cantina", "Shifts.View", "Cantina", true },
        { "Shifts.View:Cantina", "Shifts.Manage", "Cantina", false },
        { "Teams.Manage:Cantina", "Shifts.View", "Cantina", false },
        { "everywhere:Shifts.Manage", "Shifts.View", "Art", true },
        { "everywhere:Shifts.View", "Shifts.Manage", "Art", false },
        { "role:ShiftsAdmin", "Shifts.View", "Art", true },
        { "role:TeamsAdmin", "Shifts.View", "Art", false },
        { "Budget.Manage:Production", "Budget.View", "Cantina", true },
        { "Budget.Manage:Cantina", "Budget.View", "Cantina", false },
    };

    public static TheoryData<string, bool> SystemWideCases => new()
    {
        // holding, expected
        { "everywhere:EarlyEntry.View", true },
        { "role:Board", true },
        { "role:Admin", true },
        { "role:ShiftsAdmin", false },
        { "everywhere:Shifts.Manage", false },
        { "EarlyEntry.View:Cantina", false },
        { "everywhere:EarlyEntry.Manage", true },
        { "role:TeamsAdmin", true },
        { "EarlyEntry.Manage:Cantina", false },
        { "coordinator:Production", false },
        { "none", false },
    };

    [HumansTheory]
    [MemberData(nameof(Cases))]
    public async Task HasAsync_FollowsTheRules(string holding, string key, string target, bool expected)
    {
        var service = Build(holding);

        var result = await service.HasAsync(key, new Owner(Team, Id(target)));

        result.Should().Be(expected);
    }

    [HumansTheory]
    [MemberData(nameof(SystemWideCases))]
    public async Task HasAsync_SystemWide_HeldOnlyEverywhere(string holding, bool expected)
    {
        var service = Build(holding);

        var result = await service.HasAsync("EarlyEntry.View");

        result.Should().Be(expected);
    }

    [HumansFact]
    public async Task HasAsync_NoOwnerOnOwnedPermission_Throws()
    {
        var service = Build("role:Admin");

        var act = () => service.HasAsync("Shifts.Manage");

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*Shifts.Manage*applies to owners*");
    }

    [HumansFact]
    public async Task GetOwnersAsync_SystemWideHolding_ReturnsEveryOwner()
    {
        var service = Build("everywhere:Shifts.Manage");

        var owners = await service.GetOwnersAsync("Shifts.Manage");

        owners.Select(o => o.Id).Should().BeEquivalentTo(Tree.Select(n => n.Id));
    }

    [HumansFact]
    public async Task GetOwnersAsync_ReturnsOwnerWithDescendants()
    {
        var service = Build("coordinator:Production");

        var owners = await service.GetOwnersAsync("Shifts.Manage");

        owners.Select(o => o.Id).Should().BeEquivalentTo([Production, Cantina, Power]);
    }

    [HumansFact]
    public async Task HasAsync_Anonymous_ReturnsFalse()
    {
        var anonymous = Substitute.For<ICurrentUserContext>();
        anonymous.SystemName.Returns((string?)null);
        var service = Build("role:Admin", anonymous);

        (await service.HasAsync("Shifts.Manage", new Owner(Team, Cantina))).Should().BeFalse();
        (await service.GetOwnersAsync("Shifts.Manage")).Should().BeEmpty();
    }

    [HumansFact]
    public async Task HasAsync_SystemCaller_HoldsEverything()
    {
        var service = Build("none", SystemCaller());

        (await service.HasAsync("Shifts.Manage", new Owner(Team, Cantina))).Should().BeTrue();
        (await service.GetOwnersAsync("Shifts.Manage")).Select(o => o.Id)
            .Should().BeEquivalentTo(Tree.Select(n => n.Id));
    }

    [HumansFact]
    public async Task RequireAsync_NotHeld_ThrowsAccessDenied()
    {
        var service = Build("coordinator:Production");

        await service.RequireAsync("Shifts.Manage", new Owner(Team, Cantina));
        var act = () => service.RequireAsync("Shifts.Manage", new Owner(Team, Closed));

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task HoldsAsync_AnotherPerson_IgnoresTheCaller()
    {
        var service = Build("coordinator:Production", SystemCaller());

        (await service.HoldsAsync(_userId, "Shifts.Manage", new Owner(Team, Closed))).Should().BeFalse();
        (await service.HoldsAsync(_userId, "Shifts.Manage", new Owner(Team, Cantina))).Should().BeTrue();
    }

    [HumansFact]
    public async Task HasAsync_RefusesAnUndeclaredKey()
    {
        var service = Build("none");

        var act = () => service.HasAsync("Nope.Manage", new Owner(Team, Cantina));

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("key");
    }

    [HumansFact]
    public async Task HasAsync_UnlistedOwnerKind_ReturnsFalse()
    {
        var service = Build("role:Admin");

        var result = await service.HasAsync("Shifts.Manage", new Owner("Workgroup", Cantina));

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task HasAsync_SourceVersionMoves_Rebuilds()
    {
        var source = new ChangingSource();
        var service = new PermissionService(
            new PermissionHolders([new Declares(ShiftsManage)], [new Teams()], [source]),
            Substitute.For<ISystemRoleService>(),
            SignedIn());
        (await service.HasAsync("Shifts.Manage", new Owner(Team, Cantina))).Should().BeFalse();

        source.Holdings = [new Holding(_userId, new Owner(Team, Production), IsCoordinator: true, [], "Role: Coordinator")];
        source.Version++;

        (await service.HasAsync("Shifts.Manage", new Owner(Team, Cantina))).Should().BeTrue();
    }

    [HumansFact]
    public async Task HasAsync_KeyDeclaredTwice_Throws()
    {
        var service = new PermissionService(
            new PermissionHolders([new Declares(ShiftsManage), new Declares(ShiftsManage)], [], []),
            Substitute.For<ISystemRoleService>(),
            SignedIn());

        var act = () => service.HasAsync("Shifts.Manage", new Owner(Team, Cantina));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Shifts.Manage*declared by two sections*");
    }

    [HumansFact]
    public async Task GetOverviewAsync_ProjectsActiveGrants()
    {
        var adminUser = Guid.NewGuid();
        var shiftsAdminUser = Guid.NewGuid();
        var prodLead = Guid.NewGuid();
        var cantinaPlanner = Guid.NewGuid();
        var cantinaCoord = Guid.NewGuid();
        var plainMember = Guid.NewGuid();

        var roles = Substitute.For<ISystemRoleService>();
        roles.GetActiveUserIdsInRoleAsync(RoleNames.Admin, Arg.Any<CancellationToken>()).Returns([adminUser]);
        roles.GetActiveUserIdsInRoleAsync("ShiftsAdmin", Arg.Any<CancellationToken>()).Returns([shiftsAdminUser]);
        roles.GetActiveUserIdsInRoleAsync("TeamsAdmin", Arg.Any<CancellationToken>()).Returns([]);
        roles.GetActiveUserIdsInRoleAsync("FinanceAdmin", Arg.Any<CancellationToken>()).Returns([]);

        var holdings = new Holding[]
        {
            new(prodLead, new Owner(Team, Production), IsCoordinator: true, [], "Role: Coordinator"),
            new(cantinaCoord, new Owner(Team, Cantina), IsCoordinator: true, [], "Old team role"),
            new(cantinaPlanner, new Owner(Team, Cantina), IsCoordinator: false, ["Shifts.Manage", "Budget.Manage"], "Role: Shift planner"),
            new(plainMember, new Owner(Team, Cantina), IsCoordinator: false, [], "Role: Bartender"),
            new(Guid.NewGuid(), new Owner(Team, Closed), IsCoordinator: true, [], "Role: Coordinator"),
            new(Guid.NewGuid(), new Owner(Team, SystemTeam), IsCoordinator: true, [], "Role: Coordinator"),
        };

        var service = new PermissionOverviewService(
            [new Declares(ShiftsManage, TeamsManage, BudgetEdit)],
            [new Teams()],
            [new Source(holdings)],
            roles,
            [new StaticNames()],
            PassThroughLocalizerFactory());

        var overview = await service.GetOverviewAsync();

        var shifts = overview.Catalog.Single(c => string.Equals(c.Key, "Shifts.Manage", StringComparison.Ordinal));
        shifts.Title.Should().Be("Manage shifts");
        shifts.AdminRoles.Should().Equal(RoleNames.Admin, "ShiftsAdmin");
        shifts.GlobalHolderCount.Should().Be(2);
        shifts.ScopedHolderCount.Should().Be(3);

        var budget = overview.Catalog.Single(c => string.Equals(c.Key, "Budget.Manage", StringComparison.Ordinal));
        budget.TopLevelOnly.Should().BeTrue();
        budget.GlobalHolderCount.Should().Be(1);
        budget.ScopedHolderCount.Should().Be(1);

        var prodGrant = overview.Grants.Single(g => g.UserId == prodLead);
        prodGrant.OwnerName.Should().Be("Production");
        prodGrant.PermissionKeys.Should().BeEquivalentTo(["Budget.Manage", "Shifts.Manage", "Teams.Manage"]);
        prodGrant.InheritedOwners.Select(o => o.Id).Should().BeEquivalentTo([Cantina, Power]);

        // Child-owner coordinator cannot hold TopLevelOnly Budget.Manage.
        var cantinaCoordGrant = overview.Grants.Single(g => g.UserId == cantinaCoord);
        cantinaCoordGrant.OwnerName.Should().Be("Production › Cantina");
        cantinaCoordGrant.Source.Should().Be("Old team role");
        cantinaCoordGrant.PermissionKeys.Should().BeEquivalentTo(["Shifts.Manage", "Teams.Manage"]);

        // Explicit TopLevelOnly key on a child owner is ignored; zero-permission, closed and system holdings are dropped.
        overview.Grants.Single(g => g.UserId == cantinaPlanner).PermissionKeys.Should().Equal("Shifts.Manage");
        overview.Grants.Should().NotContain(g => g.UserId == plainMember);
        overview.Grants.Should().NotContain(g => g.Owner == new Owner(Team, Closed));
        overview.Grants.Should().NotContain(g => g.Owner == new Owner(Team, SystemTeam));

        overview.Grants.Single(g => g.UserId == adminUser).Source.Should().Be("System role: Admin");
        overview.Grants.Single(g => g.UserId == shiftsAdminUser).PermissionKeys.Should().Equal("Shifts.Manage");
        overview.Owners.Select(o => o.Id).Should().BeEquivalentTo([Production, Cantina, Power, Art]);
    }

    [HumansFact]
    public async Task GetOverviewAsync_ShowsSystemWideHoldings()
    {
        var roster = Guid.NewGuid();
        var roles = Substitute.For<ISystemRoleService>();
        roles.GetActiveUserIdsInRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        var holdings = new Holding[]
        {
            new(roster, Owner: null, IsCoordinator: false, ["EarlyEntry.View", "Nope.Undeclared"], "System role: ShiftsAdmin"),
            new(Guid.NewGuid(), Owner: null, IsCoordinator: true, [], "System role: TeamsAdmin"),
        };
        var service = new PermissionOverviewService(
            [new Declares(ShiftsManage, Roster)], [new Teams()], [new Source(holdings)], roles, [new StaticNames()],
            PassThroughLocalizerFactory());

        var overview = await service.GetOverviewAsync();

        var grant = overview.Grants.Should().ContainSingle().Subject;
        grant.UserId.Should().Be(roster);
        grant.IsGlobal.Should().BeTrue();
        grant.PermissionKeys.Should().Equal("EarlyEntry.View");
        grant.Source.Should().Be("System role: ShiftsAdmin");
        var entry = overview.Catalog.Single(c => string.Equals(c.Key, "EarlyEntry.View", StringComparison.Ordinal));
        entry.OwnerKinds.Should().BeEmpty();
        entry.GlobalHolderCount.Should().Be(1);
        entry.ScopedHolderCount.Should().Be(0);
    }

    [HumansFact]
    public async Task GetOverviewAsync_AppliesTheLadder()
    {
        var teamsAdminUser = Guid.NewGuid();
        var ticked = Guid.NewGuid();
        var planner = Guid.NewGuid();
        var roles = Substitute.For<ISystemRoleService>();
        roles.GetActiveUserIdsInRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        roles.GetActiveUserIdsInRoleAsync("TeamsAdmin", Arg.Any<CancellationToken>()).Returns([teamsAdminUser]);
        var holdings = new Holding[]
        {
            new(ticked, Owner: null, IsCoordinator: false, ["EarlyEntry.Manage"], "System role: EarlyEntryAdmin"),
            new(planner, new Owner(Team, Cantina), IsCoordinator: false, ["Shifts.Manage", "EarlyEntry.Manage"], "Role: Shift planner"),
        };
        var service = new PermissionOverviewService(
            [new Declares(ShiftsManage, ShiftsView, EarlyEntryManage, Roster)], [new Teams()], [new Source(holdings)],
            roles, [new StaticNames()], PassThroughLocalizerFactory());

        var overview = await service.GetOverviewAsync();

        overview.Catalog.Single(c => string.Equals(c.Key, "EarlyEntry.View", StringComparison.Ordinal))
            .AdminRoles.Should().Equal(RoleNames.Admin, RoleNames.Board, "TeamsAdmin");
        overview.Grants.Single(g => g.UserId == teamsAdminUser).PermissionKeys
            .Should().BeEquivalentTo(["EarlyEntry.Manage", "EarlyEntry.View"]);
        overview.Grants.Single(g => g.UserId == ticked).PermissionKeys
            .Should().BeEquivalentTo(["EarlyEntry.Manage", "EarlyEntry.View"]);
        // On an owner, Manage brings View of the same noun, never a system-wide permission.
        overview.Grants.Single(g => g.UserId == planner).PermissionKeys
            .Should().BeEquivalentTo(["EarlyEntry.Manage", "Shifts.Manage", "Shifts.View"]);
    }

    private PermissionService Build(string holding, ICurrentUserContext? caller = null)
    {
        var roles = Substitute.For<ISystemRoleService>();
        var holdings = new List<Holding>();
        var parts = holding.Split(':');

        if (string.Equals(parts[0], "role", StringComparison.Ordinal))
            roles.GetActiveForUserAsync(_userId, Arg.Any<CancellationToken>())
                .Returns([new SystemRoleSnapshot(parts[1], null)]);
        else
            roles.GetActiveForUserAsync(_userId, Arg.Any<CancellationToken>()).Returns([]);

        if (string.Equals(parts[0], "coordinator", StringComparison.Ordinal))
            holdings.Add(new Holding(_userId, new Owner(Team, Id(parts[1])), IsCoordinator: true, [], "Role: Coordinator"));
        else if (string.Equals(parts[0], "everywhere", StringComparison.Ordinal))
            holdings.Add(new Holding(_userId, Owner: null, IsCoordinator: false, [parts[1]], "System role: ShiftsAdmin"));
        else if (parts[0].Contains('.', StringComparison.Ordinal))
            holdings.Add(new Holding(_userId, new Owner(Team, Id(parts[1])), IsCoordinator: false, [parts[0]], "Role: Custom"));

        return new PermissionService(
            new PermissionHolders(
                [new Declares(ShiftsManage, ShiftsView, TeamsManage, BudgetEdit, BudgetView, EarlyEntryManage, Roster)],
                [new Teams()],
                [new Source(holdings)]),
            roles,
            caller ?? SignedIn());
    }

    private ICurrentUserContext SignedIn()
    {
        var caller = Substitute.For<ICurrentUserContext>();
        caller.UserId.Returns(_userId);
        caller.SystemName.Returns((string?)null);
        return caller;
    }

    private static ICurrentUserContext SystemCaller()
    {
        var caller = Substitute.For<ICurrentUserContext>();
        caller.SystemName.Returns("TestJob");
        return caller;
    }

    private static IStringLocalizerFactory PassThroughLocalizerFactory()
    {
        var localizer = Substitute.For<IStringLocalizer>();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString((string)call[0], (string)call[0]));
        var factory = Substitute.For<IStringLocalizerFactory>();
        factory.Create(Arg.Any<Type>()).Returns(localizer);
        return factory;
    }

    private static Guid Id(string name) => name switch
    {
        "Production" => Production,
        "Cantina" => Cantina,
        "Power" => Power,
        "Retired" => Retired,
        "Art" => Art,
        "Closed" => Closed,
        "SystemTeam" => SystemTeam,
        "Unknown" => Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private sealed class Declares(params Permission[] permissions) : ISectionPermissions
    {
        public IReadOnlyList<Permission> Permissions => permissions;
    }

    private sealed class Teams : IOwnerKind
    {
        public string Kind => Team;

        public long Version => 0;

        public Task<IReadOnlyList<OwnerNode>> GetOwnersAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OwnerNode>>(Tree);
    }

    private sealed class ChangingSource : IPermissionSource
    {
        public long Version { get; set; }

        public IReadOnlyList<Holding> Holdings { get; set; } = [];

        public Task<IReadOnlyList<Holding>> GetHoldingsAsync(CancellationToken ct = default) => Task.FromResult(Holdings);
    }

    private sealed class Source(IReadOnlyList<Holding> holdings) : IPermissionSource
    {
        public long Version => 0;

        public Task<IReadOnlyList<Holding>> GetHoldingsAsync(CancellationToken ct = default) =>
            Task.FromResult(holdings);
    }

    private sealed class StaticNames : IEntityNameContributor
    {
        public Task<IReadOnlyDictionary<Guid, EntityName>> ResolveNamesAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, EntityName>>(
                ids.Where(Names.ContainsKey).ToDictionary(id => id, id => Names[id]));
    }
}
