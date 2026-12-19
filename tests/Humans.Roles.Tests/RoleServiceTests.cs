using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Google.Contracts;
using Humans.Permissions.Contracts;
using Humans.Roles.Contracts;
using Humans.Roles.Data;
using Humans.Roles.Domain;
using Humans.Roles.Services;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Roles.Tests;

public sealed class RoleServiceTests
{
    private const string Team = "Team";

    // Production (department) > Cantina, Power (projects). Art is another department.
    private static readonly Guid Production = Guid.NewGuid();
    private static readonly Guid Cantina = Guid.NewGuid();
    private static readonly Guid Power = Guid.NewGuid();
    private static readonly Guid Art = Guid.NewGuid();
    private static readonly Guid Old = Guid.NewGuid();
    private static readonly Guid SystemOwner = Guid.NewGuid();

    private static readonly OwnerNode[] Tree =
    [
        new(Production, null, IsActive: true, IsSystem: false),
        new(Cantina, Production, IsActive: true, IsSystem: false),
        new(Power, Production, IsActive: true, IsSystem: false),
        new(Art, null, IsActive: true, IsSystem: false),
        new(Old, null, IsActive: false, IsSystem: false),
        new(SystemOwner, null, IsActive: true, IsSystem: true),
    ];

    private static readonly Permission ShiftsManage = new(
        "Shifts.Manage", "Manage shifts", "", [Team], TopLevelOnly: false, AdminRoles: [], typeof(RolesResource));

    private static readonly Permission BudgetEdit = new(
        "Budget.Manage", "Edit the budget", "", [Team], TopLevelOnly: true, AdminRoles: [], typeof(RolesResource));

    private readonly Guid _actor = Guid.NewGuid();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly FakeRepository _repository = new();
    private readonly FakeOwner _owner = new();
    private readonly ISystemRoleService _systemRoles = Substitute.For<ISystemRoleService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly IGoogleGroupSync _groupSync = Substitute.For<IGoogleGroupSync>();
    private readonly RoleService _service;

    public RoleServiceTests()
    {
        _systemRoles.GetActiveForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        _users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        _service = new RoleService(
            _repository,
            [new Teams()],
            [_owner],
            [new Declares(ShiftsManage, BudgetEdit)],
            [],
            _systemRoles,
            _users,
            _audit,
            _groupSync,
            new FakeClock(Instant.FromUtc(2026, 11, 21, 12, 0)),
            new KeyLocalizer(),
            new KeyLocalizerFactory(),
            _caller.AsUser(_actor),
            NullLogger<RoleService>.Instance);
    }

    [HumansFact]
    public async Task Writes_NoCaller_AreDenied()
    {
        _caller.AsSystem("test");

        var act = () => _service.CreateAsync(Owner(Cantina), Input("Bar"));

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    public static TheoryData<string, string, bool> ManageCases => new()
    {
        // who the actor is, owner, expected
        { "coordinator:Production", "Production", true },
        { "coordinator:Production", "Cantina", true },
        { "coordinator:Cantina", "Cantina", true },
        { "coordinator:Cantina", "Production", false },
        { "coordinator:Cantina", "Power", false },
        { "narrow:Cantina", "Cantina", false },
        { "none", "Cantina", false },
        { "system:RolesAdmin", "Art", true },
        { "system:Admin", "Art", true },
        { "system:TeamsAdmin", "Art", false },
    };

    [HumansTheory]
    [MemberData(nameof(ManageCases))]
    public async Task CanManageAsync_Coordinator_ManagesOwnerDownward(string actor, string owner, bool expected)
    {
        Arrange(actor);

        var result = await _service.CanManageAsync(new Owner(Team, Id(owner)), _actor);

        result.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData(false, "Roles_Refusal_InactiveOwner")]
    [InlineData(true, "Roles_Refusal_SystemOwner")]
    public async Task CreateAsync_InactiveOrSystemOwner_Refused(bool system, string expected)
    {
        Arrange("system:Admin");

        var result = await _service.CreateAsync(Owner(system ? SystemOwner : Old), Input("Planner"));

        result.Refusal.Should().Be(expected);
    }

    [HumansFact]
    public async Task UpdateAsync_StoredKeyNoLongerDeclared_IsDropped()
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Shift planner");
        role.PermissionKeys = ["Shifts.Approve", "Shifts.Manage"];
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Rota planner", keys: ["Shifts.Approve", "Shifts.Manage"]));

        result.Succeeded.Should().BeTrue();
        role.PermissionKeys.Should().Equal("Shifts.Manage");
    }

    [HumansFact]
    public async Task UpdateAsync_NewUndeclaredKey_Refused()
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Shift planner");
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Shift planner", keys: ["Shifts.Approve"]));

        result.Succeeded.Should().BeFalse();
        role.PermissionKeys.Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateAsync_InactiveOwner_Refused()
    {
        Arrange("system:Admin");
        var role = Role(Old, "Planner");
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Lead"));

        result.Refusal.Should().Be("Roles_Refusal_InactiveOwner");
        role.Name.Should().Be("Planner");
    }

    [HumansFact]
    public async Task CreateAsync_OnlyAdminsCreateTheCoordinatorRole()
    {
        Arrange("coordinator:Production");

        var result = await _service.CreateAsync(Owner(Cantina), Input("Cantina coordinator", coordinator: true));

        result.Succeeded.Should().BeFalse();
    }

    [HumansTheory]
    [InlineData("link", false, "Roles_Refusal_LinkTooLong")]
    [InlineData("description", false, "Roles_Refusal_DescriptionTooLong")]
    [InlineData("priorities", false, "Roles_Refusal_PrioritiesTooLong")]
    [InlineData("link", true, "Roles_Refusal_LinkTooLong")]
    [InlineData("description", true, "Roles_Refusal_DescriptionTooLong")]
    [InlineData("priorities", true, "Roles_Refusal_PrioritiesTooLong")]
    public async Task SaveAsync_RefusesValuesThatExceedStoredLimits(string field, bool update, string refusal)
    {
        Arrange("system:RolesAdmin");
        var input = field switch
        {
            "link" => Input("Planner") with { CustomSlug = new string('a', 101) },
            "description" => Input("Planner") with { Description = new string('a', 2001) },
            _ => Input("Planner") with { SlotCount = 51, Priorities = [.. Enumerable.Repeat(SlotPriority.Important, 51)] },
        };
        var existing = Role(Cantina, "Existing");
        if (update) _repository.Seed(existing);

        var result = update
            ? await _service.UpdateAsync(existing.Id, input)
            : await _service.CreateAsync(Owner(Cantina), input);

        result.Refusal.Should().Be(refusal);
        if (update)
            existing.Name.Should().Be("Existing");
        else
            _repository.Roles.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(101, false)]
    [InlineData(101, true)]
    [InlineData(int.MaxValue, false)]
    [InlineData(int.MaxValue, true)]
    public async Task SaveAsync_OversizedSlotCount_RefusesBeforePadding(int slots, bool update)
    {
        Arrange("system:RolesAdmin");
        var input = Input("Planner") with { SlotCount = slots, Priorities = [] };
        var existing = Role(Cantina, "Existing");
        if (update) _repository.Seed(existing);

        var result = update
            ? await _service.UpdateAsync(existing.Id, input)
            : await _service.CreateAsync(Owner(Cantina), input);

        result.Refusal.Should().Be("Roles_Refusal_PrioritiesTooLong");
        if (update)
        {
            existing.SlotCount.Should().Be(1);
            existing.Priorities.Should().Equal(SlotPriority.Important);
        }
        else
            _repository.Roles.Should().BeEmpty();
    }

    public static TheoryData<string, int, SlotPriority[], SlotPriority[], bool> PostedPriorities
    {
        get
        {
            var rows = new TheoryData<string, int, SlotPriority[], SlotPriority[], bool>();
            foreach (var update in new[] { false, true })
            {
                rows.Add("empty", 100, [], [.. Enumerable.Repeat(SlotPriority.None, 100)], update);
                rows.Add("partial", 3, [SlotPriority.Important],
                    [SlotPriority.Important, SlotPriority.None, SlotPriority.None], update);
                rows.Add("surplus", 1, [SlotPriority.Critical, SlotPriority.Important], [SlotPriority.Critical], update);
            }
            return rows;
        }
    }

    [HumansTheory]
    [MemberData(nameof(PostedPriorities))]
    public async Task SaveAsync_PostedPriorities_NormalizesAfterValidation(
        string selection, int slots, SlotPriority[] priorities, SlotPriority[] expected, bool update)
    {
        Arrange("system:RolesAdmin");
        var input = Input("Planner") with { SlotCount = slots, Priorities = priorities };
        var existing = Role(Cantina, "Existing");
        if (update) _repository.Seed(existing);

        var result = update
            ? await _service.UpdateAsync(existing.Id, input)
            : await _service.CreateAsync(Owner(Cantina), input);

        result.Succeeded.Should().BeTrue(because: selection);
        result.Role!.Priorities.Should().Equal(expected);
        _repository.Roles.Single().Priorities.Should().Equal(expected);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_UnknownPriority_Refuses(bool update)
    {
        Arrange("system:RolesAdmin");
        var input = Input("Planner") with { SlotCount = 3, Priorities = [(SlotPriority)99] };
        var existing = Role(Cantina, "Existing");
        if (update) _repository.Seed(existing);

        var result = update
            ? await _service.UpdateAsync(existing.Id, input)
            : await _service.CreateAsync(Owner(Cantina), input);

        result.Refusal.Should().Be("Roles_Refusal_Priorities");
        if (update)
            existing.Name.Should().Be("Existing");
        else
            _repository.Roles.Should().BeEmpty();
    }

    [HumansFact]
    public Task CreateAsync_LongLink_Succeeds() =>
        AssertCreatedAtLimitAsync(Input("Planner") with { CustomSlug = new string('a', 100) });

    [HumansFact]
    public Task CreateAsync_LongDescription_Succeeds() =>
        AssertCreatedAtLimitAsync(Input("Planner") with { Description = string.Concat(Enumerable.Repeat("😀", 2000)) });

    [HumansFact]
    public Task CreateAsync_MaxPriorities_Succeeds() =>
        AssertCreatedAtLimitAsync(Input("Planner") with { SlotCount = 50, Priorities = [.. Enumerable.Repeat(SlotPriority.Important, 50)] });

    [HumansFact]
    public Task CreateAsync_UnicodeName_Succeeds() =>
        AssertCreatedAtLimitAsync(Input("a" + string.Concat(Enumerable.Repeat("😀", 99))));

    private async Task AssertCreatedAtLimitAsync(RoleInput input)
    {
        Arrange("system:RolesAdmin");

        var result = await _service.CreateAsync(Owner(Cantina), input);

        result.Succeeded.Should().BeTrue();
    }

    [HumansFact]
    public async Task CreateAsync_NewRole_GetsSlug()
    {
        Arrange("coordinator:Production");

        var result = await _service.CreateAsync(Owner(Cantina), Input("Shift planner", keys: ["Shifts.Manage"]));

        result.Role!.Slug.Should().Be("shift-planner");
        result.Role.PermissionKeys.Should().Equal("Shifts.Manage");
    }

    public static TheoryData<string, string[]> RefusedInputs => new()
    {
        { "shift planner", [] },
        { "Lead", ["Budget.Manage"] },
        { "Lead", ["Nope.Manage"] },
    };

    [HumansTheory]
    [MemberData(nameof(RefusedInputs))]
    public async Task CreateAsync_RefusesBadInput(string name, string[] keys)
    {
        Arrange("coordinator:Production");
        _repository.Seed(Role(Cantina, "Shift planner"));

        var result = await _service.CreateAsync(Owner(Cantina), Input(name, keys: keys));

        result.Succeeded.Should().BeFalse();
    }

    [HumansFact]
    public async Task CreateAsync_RefusesASecondCoordinatorRole()
    {
        Arrange("system:RolesAdmin");
        _repository.Seed(Role(Cantina, "Coordinator", coordinator: true));

        var result = await _service.CreateAsync(Owner(Cantina), Input("Lead", coordinator: true));

        result.Succeeded.Should().BeFalse();
    }

    [HumansFact]
    public async Task AssignAsync_OwnerAllows_TakesLowestOpenSlot()
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Shift planner", slots: 3);
        role.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = Guid.NewGuid(), Slot = 0 });
        _repository.Seed(role);
        var person = Guid.NewGuid();

        var result = await _service.AssignAsync(role.Id, person);

        _owner.Asked.Should().Equal((Cantina, person));
        result.Role!.Holders.Should().Contain(h => h.UserId == person && h.Slot == 1);
    }

    [HumansFact]
    public async Task Assign_UnavailablePerson_RefusesBeforeOwnerMutation()
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Shift planner");
        _repository.Seed(role);
        var personId = Guid.NewGuid();
        _users.GetUserInfoAsync(personId, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);

        var result = await _service.AssignAsync(role.Id, personId);

        result.Refusal.Should().Be("Roles_Refusal_NoPerson");
        role.Assignments.Should().BeEmpty();
        _owner.Asked.Should().BeEmpty();
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Assign_ArchivedId_UsesSurvivor(bool alreadyAssigned)
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Shift planner", slots: 2);
        _repository.Seed(role);
        var archivedId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var survivor = (await _users.GetUserInfoAsync(survivorId))!;
        _users.GetUserInfoAsync(archivedId, Arg.Any<CancellationToken>()).Returns(survivor);
        if (alreadyAssigned)
            role.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = survivorId, Slot = 0 });

        var result = await _service.AssignAsync(role.Id, archivedId);

        if (alreadyAssigned)
        {
            result.Refusal.Should().Be("Roles_Refusal_AlreadyHolds");
            _owner.Asked.Should().BeEmpty();
            _audit.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Succeeded.Should().BeTrue();
            _owner.Asked.Should().Equal((Cantina, survivorId));
            await _audit.Received(1).LogAsync(RolesAuditActions.HolderAdded, RoleService.AuditSubjectType, role.Id,
                Arg.Any<string>(), _actor, survivorId, AuditSubjectTypes.User);
        }
        role.Assignments.Should().NotBeEmpty().And.OnlyContain(a => a.UserId == survivorId);
    }

    [HumansFact]
    public async Task AssignAsync_StopsWhenTheOwnerRefuses()
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Shift planner");
        _repository.Seed(role);
        _owner.Refusal = "System teams don't have roles.";

        var result = await _service.AssignAsync(role.Id, Guid.NewGuid());

        result.Refusal.Should().Be("System teams don't have roles.");
        _repository.Roles.Single(r => r.Id == role.Id).Assignments.Should().BeEmpty();
    }

    [HumansFact]
    public async Task RemoveAsync_TakesThePersonOutOfThatOwnersRolesOnly()
    {
        var person = Guid.NewGuid();
        var cantinaRole = Role(Cantina, "Shift planner");
        var artRole = Role(Art, "Painter");
        foreach (var role in new[] { cantinaRole, artRole })
            role.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = person, Slot = 0 });
        _repository.Seed(cantinaRole);
        _repository.Seed(artRole);

        await _service.RemoveAsync(Owner(Cantina), person, person);

        cantinaRole.Assignments.Should().BeEmpty();
        artRole.Assignments.Should().ContainSingle();
    }

    public static TheoryData<string, string, bool, bool> VisibleCases => new()
    {
        // who the actor is, owner, public, expected
        { "none", "Cantina", true, true },
        { "none", "Cantina", false, false },
        { "coordinator:Production", "Cantina", false, true },
        { "system:Board", "Cantina", false, true },
        { "none", "Art", true, false },
        { "system:Board", "Art", true, true },
        { "system:Board", "Old", true, false },
    };

    [HumansTheory]
    [MemberData(nameof(VisibleCases))]
    public async Task GetVisibleRolesAsync_PrivateHiddenOrInactive_IsLeftOut(string actor, string owner, bool isPublic, bool expected)
    {
        Arrange(actor);
        var role = Role(Id(owner), "Shift planner");
        role.IsPublic = isPublic;
        _repository.Seed(role);

        var visible = await _service.GetVisibleRolesAsync(_actor);

        visible.Any(r => r.Id == role.Id).Should().Be(expected);
    }

    [HumansFact]
    public async Task GetContactsAsync_FallsBackToTheNearestCoordinatorAbove()
    {
        var lead = Guid.NewGuid();
        var coordinator = Role(Production, "Coordinator", coordinator: true);
        coordinator.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = coordinator.Id, UserId = lead, Slot = 0 });
        _repository.Seed(coordinator);
        _repository.Seed(Role(Cantina, "Coordinator", coordinator: true));

        var contacts = await _service.GetContactsAsync(Owner(Cantina));

        contacts.Should().Equal(lead);
    }

    [HumansFact]
    public async Task ImportAsync_NewRole_KeepsIdSlotsAssignedAt()
    {
        var id = Guid.NewGuid();
        var holder = Guid.NewGuid();
        var assignedAt = Instant.FromUtc(2025, 3, 1, 0, 0);

        var refusal = await _service.ImportAsync(Owner(Cantina),
            Import(id, "Bar lead", slots: 3, priorities: [SlotPriority.Critical], holders: [new(holder, 2, assignedAt)]), _actor);

        refusal.Should().BeNull();
        var role = _repository.Roles.Single(r => r.Id == id);
        role.Priorities.Should().Equal(SlotPriority.Critical, SlotPriority.None, SlotPriority.None);
        role.PermissionKeys.Should().BeEmpty();
        role.Assignments.Should().ContainSingle(a => a.UserId == holder && a.Slot == 2 && a.AssignedAt == assignedAt);
        _repository.Saves.Should().Be(1);
        await _audit.Received(1).LogAsync(RolesAuditActions.HolderAdded, Arg.Any<string>(), id, Arg.Any<string>(),
            _actor, holder, Arg.Any<string?>());
    }

    [HumansFact]
    public async Task ImportAsync_IdAlreadyHere_DoesNothing()
    {
        var existing = Role(Cantina, "Renamed later");
        _repository.Seed(existing);

        var refusal = await _service.ImportAsync(Owner(Cantina),
            Import(existing.Id, "Bar lead", holders: [new(Guid.NewGuid(), 0, Instant.MinValue)]), _actor);

        refusal.Should().BeNull();
        existing.Assignments.Should().BeEmpty();
        _repository.Saves.Should().Be(0);
    }

    [HumansFact]
    public async Task ImportAsync_SameNameRole_SeatsMissingHoldersInFreeSlots()
    {
        var kept = Guid.NewGuid();
        var added = Guid.NewGuid();
        var handMade = Role(Cantina, "Bar Lead", slots: 2);
        handMade.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = handMade.Id, UserId = kept, Slot = 0 });
        _repository.Seed(handMade);

        var refusal = await _service.ImportAsync(Owner(Cantina),
            Import(Guid.NewGuid(), "bar lead", slots: 2, holders: [new(kept, 1, Instant.MinValue), new(added, 0, Instant.MinValue)]),
            _actor);

        refusal.Should().BeNull();
        _repository.Roles.Should().ContainSingle();
        handMade.Assignments.Select(a => (a.UserId, a.Slot)).Should().BeEquivalentTo([(kept, 0), (added, 1)]);
    }

    [HumansTheory]
    [InlineData(true, false, true, "free slot")]
    [InlineData(false, true, true, "coordinator")]
    [InlineData(false, false, false, "public visibility")]
    public async Task ImportAsync_SameNameRoleThatDoesNotFit_Refuses(
        bool tooManyHolders, bool isCoordinator, bool isPublic, string expectedFragment)
    {
        var handMade = Role(Cantina, "Bar lead");
        _repository.Seed(handMade);
        var import = Import(Guid.NewGuid(), "Bar lead", holders: tooManyHolders
            ? [new(Guid.NewGuid(), 0, Instant.MinValue), new(Guid.NewGuid(), 1, Instant.MinValue)]
            : []) with
        {
            IsCoordinator = isCoordinator,
            IsPublic = isPublic,
            SlotCount = 2,
        };

        var refusal = await _service.ImportAsync(Owner(Cantina), import, _actor);

        refusal.Should().Contain(expectedFragment);
        handMade.Assignments.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ImportAsync_MissingOwner_RefusesWithReason()
    {
        var refusal = await _service.ImportAsync(Owner(Guid.NewGuid()), Import(Guid.NewGuid(), "Bar lead"), _actor);

        refusal.Should().Contain("does not exist");
        _repository.Roles.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ImportAsync_InactiveOwner_Refuses()
    {
        var refusal = await _service.ImportAsync(Owner(Old), Import(Guid.NewGuid(), "Bar lead"), _actor);

        refusal.Should().Contain("inactive");
        _repository.Roles.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ImportAsync_SystemOwner_RefusesWithReason()
    {
        var refusal = await _service.ImportAsync(Owner(SystemOwner), Import(Guid.NewGuid(), "Bar lead"), _actor);

        refusal.Should().Contain("system owner");
        _repository.Roles.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ImportAsync_NoActor_AuditsAsSystemRun()
    {
        var id = Guid.NewGuid();

        await _service.ImportAsync(Owner(Cantina), Import(id, "Bar lead"), actorUserId: null);

        await _audit.Received(1).LogAsync(RolesAuditActions.RoleCreated, Arg.Any<string>(), id, Arg.Any<string>(),
            RoleService.ImportJobName, Cantina, Team);
    }

    [HumansFact]
    public async Task SeedCoordinatorsAsync_NoCoordinatorRole_CreatesOneHoldingEveryone()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await _service.SeedCoordinatorsAsync(Owner(Cantina), [first, second]);
        await _service.SeedCoordinatorsAsync(Owner(Cantina), [first]);

        var role = _repository.Roles.Single();
        role.IsCoordinator.Should().BeTrue();
        role.SlotCount.Should().Be(2);
        role.Priorities.Should().HaveCount(2);
        role.Assignments.Select(a => (a.UserId, a.Slot)).Should().BeEquivalentTo([(first, 0), (second, 1)]);
        _repository.Saves.Should().Be(1);
    }

    [HumansFact]
    public async Task UpdateAsync_GroupAddress_StoresLocalPart()
    {
        Arrange("system:RolesAdmin");
        var role = Role(Cantina, "Coordinators");
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Coordinators") with { GoogleGroup = " Cantina-Leads@nobodies.team " });

        result.Succeeded.Should().BeTrue();
        result.Warning.Should().BeNull();
        role.GoogleGroupPrefix.Should().Be("cantina-leads");
        result.Role!.GoogleGroupEmail.Should().Be("cantina-leads@nobodies.team");
        await _groupSync.Received(1).RequestSyncAsync("cantina-leads@nobodies.team", Arg.Any<CancellationToken>(), Arg.Any<Humans.Base.Enums.GoogleSyncSource>());
        await _audit.Received(1).LogAsync(RolesAuditActions.RoleUpdated, Arg.Any<string>(), role.Id,
            Arg.Is<string>(d => d.Contains("email group set to cantina-leads@nobodies.team")), _actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task UpdateAsync_GroupAddressInUse_SavesWithWarning()
    {
        Arrange("system:Admin");
        var role = Role(Cantina, "Coordinators");
        _repository.Seed(role);
        _groupSync.IsClaimedAsync("cantina@nobodies.team", Arg.Any<CancellationToken>()).Returns(true);

        var result = await _service.UpdateAsync(role.Id, Input("Coordinators") with { GoogleGroup = "cantina" });

        result.Succeeded.Should().BeTrue();
        result.Warning.Should().Contain("cantina@nobodies.team");
        role.GoogleGroupPrefix.Should().Be("cantina");
    }

    [HumansFact]
    public async Task UpdateAsync_AddressOnAnotherRole_Refused()
    {
        Arrange("system:Admin");
        var other = Role(Power, "Leads");
        other.GoogleGroupPrefix = "leads";
        var role = Role(Cantina, "Coordinators");
        _repository.Seed(other);
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Coordinators") with { GoogleGroup = "leads" });

        result.Refusal.Should().Be("Another role already uses this email address.");
        role.GoogleGroupPrefix.Should().BeNull();
    }

    [HumansFact]
    public async Task UpdateAsync_HeldRoleTurnsCoordinator_Refused()
    {
        Arrange("system:RolesAdmin");
        var role = Role(Cantina, "Planner");
        role.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = Guid.NewGuid(), Slot = 0 });
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Planner", coordinator: true));

        result.Refusal.Should().Be("Roles_Refusal_CoordinatorHasHolders");
        role.IsCoordinator.Should().BeFalse();
    }

    [HumansFact]
    public async Task UpdateAsync_CoordinatorSetsGroupAddress_Refused()
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Planner");
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Planner") with { GoogleGroup = "board" });

        result.Refusal.Should().Be("Roles_Refusal_NotAllowed");
        role.GoogleGroupPrefix.Should().BeNull();
        await _groupSync.DidNotReceiveWithAnyArgs().IsClaimedAsync(default!, default);
    }

    [HumansFact]
    public async Task UpdateAsync_CoordinatorKeepsGroupAddress_Allowed()
    {
        Arrange("coordinator:Production");
        var role = Role(Cantina, "Planner");
        role.GoogleGroupPrefix = "cantina-planners";
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Planner") with { SlotCount = 1, GoogleGroup = "cantina-planners" });

        result.Succeeded.Should().BeTrue();
        role.GoogleGroupPrefix.Should().Be("cantina-planners");
    }

    [HumansTheory]
    [InlineData("cantina@example.org")]
    [InlineData("Cantina leads")]
    [InlineData("-cantina")]
    public async Task UpdateAsync_InvalidGroupAddress_Refused(string address)
    {
        Arrange("system:RolesAdmin");
        var role = Role(Cantina, "Coordinators");
        _repository.Seed(role);

        var result = await _service.UpdateAsync(role.Id, Input("Coordinators") with { GoogleGroup = address });

        result.Succeeded.Should().BeFalse();
        role.GoogleGroupPrefix.Should().BeNull();
    }

    [HumansFact]
    public async Task GroupSource_RoleAddress_ClaimsHoldersOnly()
    {
        var holder = Guid.NewGuid();
        var leads = new RoleInfo(Guid.NewGuid(), Owner(Cantina), "Leads", "leads", null, null, 2, [], 0, RolePeriod.YearRound,
            null, true, true, [], [new RoleHolder(holder, 0)], "cantina-leads@nobodies.team");
        var plain = leads with { Id = Guid.NewGuid(), Name = "Crew", GoogleGroupEmail = null, Holders = [new RoleHolder(Guid.NewGuid(), 0)] };
        var roles = Substitute.For<IRoleService>();
        roles.GetRolesAsync(Arg.Any<CancellationToken>()).Returns([leads, plain]);

        var claims = await new RoleGoogleGroupSource(roles, NullLogger<RoleGoogleGroupSource>.Instance).GetExpectedAsync();

        claims.Should().ContainSingle();
        claims["cantina-leads@nobodies.team"].Should().Equal(holder);
    }

    [HumansFact]
    public async Task GroupSource_TwoRolesOneAddress_ClaimsBothHolders()
    {
        var first = new RoleInfo(Guid.NewGuid(), Owner(Cantina), "Leads", "leads", null, null, 1, [], 0, RolePeriod.YearRound,
            null, true, false, [], [new RoleHolder(Guid.NewGuid(), 0)], "leads@nobodies.team");
        var second = first with { Id = Guid.NewGuid(), Owner = Owner(Power), Holders = [new RoleHolder(Guid.NewGuid(), 0)] };
        var roles = Substitute.For<IRoleService>();
        roles.GetRolesAsync(Arg.Any<CancellationToken>()).Returns([first, second]);

        var claims = await new RoleGoogleGroupSource(roles, NullLogger<RoleGoogleGroupSource>.Instance).GetExpectedAsync();

        claims["leads@nobodies.team"].Should().BeEquivalentTo([first.Holders[0].UserId, second.Holders[0].UserId]);
    }

    private static RoleImport Import(Guid id, string name, int slots = 1, IReadOnlyList<SlotPriority>? priorities = null,
        IReadOnlyList<RoleImportHolder>? holders = null) =>
        new(id, name, null, slots, priorities ?? [], 0, RolePeriod.YearRound, null, IsPublic: true, IsCoordinator: false,
            holders ?? []);
    private void Arrange(string actor)
    {
        var parts = actor.Split(':');
        switch (parts[0])
        {
            case "system":
                _systemRoles.GetActiveForUserAsync(_actor, Arg.Any<CancellationToken>())
                    .Returns([new SystemRoleSnapshot(parts[1], null)]);
                break;
            case "coordinator":
            case "narrow":
                var role = Role(Id(parts[1]), parts[0], coordinator: string.Equals(parts[0], "coordinator", StringComparison.Ordinal));
                role.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = _actor, Slot = 0 });
                _repository.Seed(role);
                break;
        }
    }

    private static Owner Owner(Guid id) => new(Team, id);

    private static Role Role(Guid owner, string name, bool coordinator = false, int slots = 1) => new()
    {
        Id = Guid.NewGuid(),
        OwnerKind = Team,
        OwnerId = owner,
        Name = name,
        Slug = name.ToLowerInvariant().Replace(' ', '-'),
        SlotCount = slots,
        Priorities = [.. Enumerable.Repeat(SlotPriority.Important, slots)],
        IsCoordinator = coordinator,
    };

    private static RoleInput Input(string name, bool coordinator = false, IReadOnlyList<string>? keys = null) => new(
        name, null, null, 1, [SlotPriority.Important], 0, RolePeriod.YearRound, null, true, coordinator, keys ?? []);

    private static Guid Id(string name) => name switch
    {
        "Production" => Production,
        "Cantina" => Cantina,
        "Power" => Power,
        "Art" => Art,
        "Old" => Old,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private sealed class Teams : IOwnerKind
    {
        public string Kind => Team;

        public long Version => 0;

        public Task<IReadOnlyList<OwnerNode>> GetOwnersAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OwnerNode>>(Tree);
    }

    private sealed class FakeOwner : IRoleOwner
    {
        public List<(Guid, Guid)> Asked { get; } = [];

        public string? Refusal { get; set; }

        public string Kind => Team;

        public long Version => 0;

        public Task<string?> EnsureMemberAsync(Guid ownerId, Guid userId, Guid actorUserId, CancellationToken ct = default)
        {
            Asked.Add((ownerId, userId));
            return Task.FromResult(Refusal);
        }

        /// <summary>Art is hidden.</summary>
        public Task<IReadOnlyList<RoleOwnerInfo>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RoleOwnerInfo>>(
                [.. Tree.Select(n => new RoleOwnerInfo(n.Id, n.Id.ToString("N"), n.Id.ToString("N"), IsHidden: n.Id == Art, "/"))]);
    }

    private sealed class KeyLocalizer : IStringLocalizer<RolesResource>
    {
        public LocalizedString this[string name] => new(name, name);

        public LocalizedString this[string name, params object[] arguments] => new(name, name);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }

    private sealed class KeyLocalizerFactory : IStringLocalizerFactory
    {
        public IStringLocalizer Create(Type resourceSource) => new KeyLocalizer();

        public IStringLocalizer Create(string baseName, string location) => new KeyLocalizer();
    }

    private sealed class Declares(params Permission[] permissions) : ISectionPermissions
    {
        public IReadOnlyList<Permission> Permissions => permissions;
    }

    private sealed class FakeRepository : IRoleRepository
    {
        public List<Role> Roles { get; } = [];

        public void Seed(Role role) => Roles.Add(role);

        public Task<IReadOnlyList<Role>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Role>>(Roles);

        public Task AddAsync(Role role, CancellationToken ct = default)
        {
            Roles.Add(role);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Role role, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> SaveWithAssignmentsAsync(
            Role role, bool isNew, IReadOnlyList<RoleAssignment> added, CancellationToken ct = default)
        {
            if (isNew)
                Roles.Add(role);
            foreach (var assignment in added)
                role.Assignments.Add(assignment);
            Saves++;
            return Task.FromResult(true);
        }

        public int Saves { get; private set; }

        public Task<bool> DeleteAsync(Guid roleId, CancellationToken ct = default) =>
            Task.FromResult(Roles.RemoveAll(r => r.Id == roleId) > 0);

        public Task<bool> AddAssignmentAsync(RoleAssignment assignment, CancellationToken ct = default)
        {
            Roles.Single(r => r.Id == assignment.RoleId).Assignments.Add(assignment);
            return Task.FromResult(true);
        }

        public Task<bool> RemoveAssignmentAsync(Guid roleId, Guid userId, CancellationToken ct = default)
        {
            var role = Roles.Single(r => r.Id == roleId);
            var row = role.Assignments.FirstOrDefault(a => a.UserId == userId);
            return Task.FromResult(row is not null && role.Assignments.Remove(row));
        }

        public Task<IReadOnlyList<Guid>> RemoveAssignmentsAsync(
            Guid userId, IReadOnlyCollection<Guid>? roleIds, CancellationToken ct = default)
        {
            var removed = new List<Guid>();
            foreach (var role in Roles.Where(r => roleIds is null || roleIds.Contains(r.Id)))
            {
                if (role.Assignments.FirstOrDefault(a => a.UserId == userId) is { } row && role.Assignments.Remove(row))
                    removed.Add(role.Id);
            }

            return Task.FromResult<IReadOnlyList<Guid>>(removed);
        }

        public Task<int> ReassignUserAsync(Guid fromUserId, Guid toUserId, CancellationToken ct = default) =>
            Task.FromResult(0);
    }
}
