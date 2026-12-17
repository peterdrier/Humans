using Microsoft.Extensions.Logging.Abstractions;
using Humans.Google.Contracts;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Roles.Authorization;
using Humans.Roles.Contracts;
using Humans.Roles.Data;
using Humans.Roles.Domain;
using Humans.Roles.Mcp;
using Humans.Roles.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;
using Role = Humans.Roles.Domain.Role;

namespace Humans.Roles.Tests;

public sealed class RolesMcpToolTests
{
    private readonly Guid _actor = Guid.NewGuid();
    private readonly Guid _parent = Guid.NewGuid();
    private readonly Guid _child = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _inactive = Guid.NewGuid();
    private readonly List<Role> _stored = [];
    private readonly IRoleRepository _repository = Substitute.For<IRoleRepository>();
    private readonly ISystemRoleService _systemRoles = Substitute.For<ISystemRoleService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly RoleService _service;

    public RolesMcpToolTests()
    {
        _repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns(_stored);
        _repository.When(r => r.AddAsync(Arg.Any<Role>(), Arg.Any<CancellationToken>()))
            .Do(call => _stored.Add(call.Arg<Role>()));
        _systemRoles.GetActiveForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        _users.GetUserInfoAsync(_actor, Arg.Any<CancellationToken>()).Returns(UserFixtures.MakeUserInfo(_actor));
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(call.Arg<IEnumerable<Guid>>()
                .Distinct().ToDictionary(id => id, id => UserFixtures.MakeUserInfo(id) with
                {
                    BurnerName = "Spark",
                    FirstName = "PrivateLegalName",
                    LastName = "PrivateSurname",
                    IdentityEmailColumn = "private@example.org",
                })));
        var tree = Substitute.For<IOwnerKind>();
        tree.Kind.Returns("Team");
        tree.GetOwnersAsync(Arg.Any<CancellationToken>()).Returns([
            new(_parent, null, true, false), new(_child, _parent, true, false),
            new(_other, null, true, false), new(_inactive, null, false, false)]);
        var owner = Substitute.For<IRoleOwner>();
        owner.Kind.Returns("Team");
        owner.ListAsync(Arg.Any<CancellationToken>()).Returns([
            new(_parent, "production", "Production", false, "/Teams/production"),
            new(_child, "cantina", "Cantina", false, "/Teams/cantina"),
            new(_other, "secret", "Secret", true, "/Teams/secret"),
            new(_inactive, "old", "Old", false, "/Teams/old")]);
        var catalog = Substitute.For<ISectionPermissions>();
        catalog.Permissions.Returns([new Permission("Shifts.Manage", "Manage shifts", "", ["Team"], false, [], typeof(RolesResource))]);
        var localizer = Substitute.For<IStringLocalizer<RolesResource>>();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var factory = Substitute.For<IStringLocalizerFactory>();
        factory.Create(Arg.Any<Type>()).Returns(localizer);
        _service = new RoleService(_repository, [tree], [owner], [catalog], [], _systemRoles, _users, _audit,
            Substitute.For<IGoogleGroupSync>(), new FakeClock(Instant.FromUtc(2026, 12, 11, 12, 0)), localizer, factory,
            new FakeCurrentUserContext().AsUser(_actor), NullLogger<RoleService>.Instance);
    }

    private RequestContext<CallToolRequestParams> Context() =>
        new(Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" })
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _actor.ToString())], "test")),
        };

    private RolesTool Reads() => new(_service, _users);
    private RoleManagerTool Writes() => new(_service, _users);

    private void SystemRole(string name) => _systemRoles.GetActiveForUserAsync(_actor, Arg.Any<CancellationToken>())
        .Returns([new SystemRoleSnapshot(name, null)]);

    private Role Seed(Guid owner, bool isPublic = true, bool coordinator = false, Guid? holder = null)
    {
        var role = new Role
        {
            Id = Guid.NewGuid(),
            OwnerKind = "Team",
            OwnerId = owner,
            Name = "Planner",
            Slug = "planner",
            IsPublic = isPublic,
            IsCoordinator = coordinator,
            SlotCount = 2,
            Priorities = [SlotPriority.Critical, SlotPriority.Important],
            EstimatedHours = 40,
        };
        if (holder is { } person)
            role.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = person, Slot = 0 });
        _stored.Add(role);
        return role;
    }

    [HumansTheory]
    [InlineData("member", false)]
    [InlineData("Board", false)]
    [InlineData("TeamsAdmin", false)]
    [InlineData("RolesAdmin", true)]
    [InlineData("Admin", true)]
    [InlineData("coordinator", true)]
    public async Task Discovery_ActorCapabilities_SelectManagers(string actor, bool allowed)
    {
        if (string.Equals(actor, "coordinator", StringComparison.Ordinal)) Seed(_parent, coordinator: true, holder: _actor);
        else SystemRole(actor);
        using var provider = new ServiceCollection().AddLogging()
            .AddAuthorizationCore(o => ((ISectionPolicies)new Section()).AddPolicies(o))
            .AddSingleton<IAuthorizationHandler>(new RolesManagerHandler(_service))
            .BuildServiceProvider();

        var result = await provider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(Context().User!, RolesManagerPolicy.Name);

        result.Succeeded.Should().Be(allowed);
        typeof(RoleManagerTool).GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(RolesManagerPolicy.Name);
        typeof(RolesTool).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData("member", 1)]
    [InlineData("Board", 3)]
    [InlineData("Admin", 3)]
    [InlineData("RolesAdmin", 3)]
    public async Task Roles_Visibility_MatchesBrowser(string actor, int count)
    {
        SystemRole(actor);
        Seed(_child);
        Seed(_child, isPublic: false);
        Seed(_other);
        Seed(_inactive);

        var rows = (IReadOnlyList<RoleMcpRow>)await Reads().RolesAsync(Context());

        rows.Should().HaveCount(count);
        rows.Should().NotContain(r => r.Owner == "Team/old");
    }

    [HumansTheory]
    [InlineData("member", false)]
    [InlineData("Board", false)]
    [InlineData("RolesAdmin", true)]
    [InlineData("coordinator", true)]
    public async Task Roles_HourEstimates_MatchesManagerForm(string actor, bool seesHours)
    {
        if (string.Equals(actor, "coordinator", StringComparison.Ordinal)) Seed(_parent, coordinator: true, holder: _actor);
        else SystemRole(actor);
        var role = Seed(_child);

        var detail = (RoleMcpView)await Reads().RolesAsync(Context(), id: role.Id);
        var list = (IReadOnlyList<RoleMcpRow>)await Reads().RolesAsync(Context(), owner: "cantina");

        detail.Hours.Should().Be(seesHours ? 40 : null);
        list.Single().Hours.Should().Be(detail.Hours);
    }

    [HumansFact]
    public async Task Roles_AncestorCoordinator_SeesPrivateDescendant()
    {
        Seed(_parent, coordinator: true, holder: _actor);
        var role = Seed(_child, isPublic: false);

        var result = (RoleMcpView)await Reads().RolesAsync(Context(), id: role.Id);

        result.Hidden.Should().BeTrue();
    }

    [HumansFact]
    public async Task Roles_PrivateDetail_RefusesNonViewer()
    {
        var role = Seed(_child, isPublic: false);

        var act = () => Reads().RolesAsync(Context(), id: role.Id);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("No such role.");
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Roles_OwnerFilter_SelectsOpenSlots(bool byId)
    {
        var open = Seed(_child);
        Seed(_parent);
        var full = Seed(_child, holder: Guid.NewGuid());
        full.SlotCount = 1;
        full.Priorities = [SlotPriority.Important];

        var rows = (IReadOnlyList<RoleMcpRow>)await Reads().RolesAsync(Context(),
            owner: byId ? _child.ToString() : "cantina", openOnly: true);

        rows.Should().ContainSingle().Which.Id.Should().Be(open.Id);
    }

    [HumansFact]
    public async Task Roles_HolderData_ExportsOnlyAllowedFields()
    {
        SystemRole("Admin");
        var holder = Guid.NewGuid();
        var role = Seed(_child, holder: holder);
        role.Description = "Prepare the kitchen";

        var result = (RoleMcpView)await Reads().RolesAsync(Context(), id: role.Id);
        var json = JsonSerializer.Serialize(result);

        result.Holders.Should().Equal(new RoleMcpHolder(holder, "Spark", 1));
        result.Description.Should().Be("Prepare the kitchen");
        result.Open.Should().Be(1);
        json.Should().NotContain("PrivateLegalName").And.NotContain("PrivateSurname").And.NotContain("private@example.org");
    }

    [HumansTheory]
    [InlineData("member")]
    [InlineData("Board")]
    [InlineData("sibling")]
    public async Task Manage_UnauthorizedOwner_Refuses(string actor)
    {
        if (string.Equals(actor, "sibling", StringComparison.Ordinal)) Seed(_other, coordinator: true, holder: _actor);
        else SystemRole(actor);
        var role = Seed(_child);

        var add = () => Writes().ManageAsync(Context(), RoleManageAction.Add, owner: "cantina", name: "Cook");
        var edit = () => Writes().ManageAsync(Context(), RoleManageAction.Edit, id: role.Id, description: "changed");

        await add.Should().ThrowAsync<McpException>();
        await edit.Should().ThrowAsync<McpException>();
        role.Description.Should().BeNull();
        await _repository.DidNotReceive().AddAsync(Arg.Any<Role>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().UpdateAsync(Arg.Any<Role>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Roles_Managed_IncludesEmptyDescendants()
    {
        Seed(_parent, coordinator: true, holder: _actor);
        var json = JsonSerializer.Serialize(await Reads().RolesAsync(Context(), managed: true));
        json.Should().Contain(_child.ToString()).And.NotContain(_other.ToString()).And.NotContain(_inactive.ToString());
    }

    [HumansFact]
    public async Task Add_DefaultsToHidden_UntilPublished()
    {
        SystemRole("RolesAdmin");
        var draft = await Writes().ManageAsync(Context(), RoleManageAction.Add, owner: "cantina", name: "Greeter");
        draft.Hidden.Should().BeTrue();
        var published = await Writes().ManageAsync(Context(), RoleManageAction.Edit, id: draft.Id, hidden: false);
        published.Hidden.Should().BeFalse();
    }

    [HumansFact]
    public async Task Add_AncestorCoordinator_CreatesAuditedDraft()
    {
        Seed(_parent, coordinator: true, holder: _actor);

        var result = await Writes().ManageAsync(Context(), RoleManageAction.Add, owner: "cantina", name: "Cook",
            description: "Prepare meals", slots: 2, priorities: [SlotPriority.Critical, SlotPriority.NiceToHave],
            hours: "70", period: RolePeriod.Build, hidden: true);

        result.Hidden.Should().BeTrue();
        result.Slots.Should().Be(2);
        result.Hours.Should().Be(70);
        result.Period.Should().Be("Build");
        result.Priorities.Should().Equal("Critical", "NiceToHave");
        _stored.Single(r => r.Id == result.Id).PermissionKeys.Should().BeEmpty();
        await _audit.Received(1).LogAsync(RolesAuditActions.RoleCreated, RoleService.AuditSubjectType, result.Id,
            Arg.Any<string>(), _actor, _child, "Team");
    }

    [HumansFact]
    public async Task Edit_OmittedFields_PreservesExistingPlan()
    {
        SystemRole("RolesAdmin");
        var role = Seed(_child, isPublic: false, holder: Guid.NewGuid());
        role.Description = "Keep this";
        role.CustomSlug = "kitchen-lead";
        role.SortOrder = 7;
        role.Period = RolePeriod.Strike;
        role.PermissionKeys = ["Shifts.Manage"];

        await Writes().ManageAsync(Context(), RoleManageAction.Edit, id: role.Id, name: "Kitchen planner");

        role.Description.Should().Be("Keep this");
        role.CustomSlug.Should().Be("kitchen-lead");
        role.SortOrder.Should().Be(7);
        role.Period.Should().Be(RolePeriod.Strike);
        role.EstimatedHours.Should().Be(40);
        role.IsPublic.Should().BeFalse();
        role.Priorities.Should().Equal(SlotPriority.Critical, SlotPriority.Important);
        role.PermissionKeys.Should().Equal("Shifts.Manage");
        role.Assignments.Should().ContainSingle();
        await _audit.Received(1).LogAsync(RolesAuditActions.RoleUpdated, RoleService.AuditSubjectType, role.Id,
            Arg.Any<string>(), _actor, _child, "Team");
    }

    [HumansFact]
    public async Task Edit_ExplicitFields_UpdatesPlan()
    {
        SystemRole("RolesAdmin");
        var role = Seed(_child);
        role.Description = "Clear this";

        await Writes().ManageAsync(Context(), RoleManageAction.Edit, id: role.Id, description: "", hours: "",
            slots: 3, priorities: [SlotPriority.NiceToHave], period: RolePeriod.Event, hidden: true);

        role.Description.Should().BeNull();
        role.EstimatedHours.Should().BeNull();
        role.SlotCount.Should().Be(3);
        role.Priorities.Should().Equal(SlotPriority.NiceToHave, SlotPriority.None, SlotPriority.None);
        role.Period.Should().Be(RolePeriod.Event);
        role.IsPublic.Should().BeFalse();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Edit_CoordinatorRole_RequiresRolesAdmin(bool admin)
    {
        var role = Seed(_child, coordinator: true, holder: _actor);
        if (admin) SystemRole("RolesAdmin");
        var act = () => Writes().ManageAsync(Context(), RoleManageAction.Edit, id: role.Id, description: "Plan");

        if (admin)
        {
            await act();
            role.Description.Should().Be("Plan");
            role.IsCoordinator.Should().BeTrue();
            role.Assignments.Should().ContainSingle();
        }
        else
        {
            await act.Should().ThrowAsync<McpException>();
            role.Description.Should().BeNull();
        }
    }

    [HumansTheory]
    [InlineData("-1")]
    [InlineData("1.5")]
    public async Task Edit_InvalidHours_LeavesPlanUnchanged(string hours)
    {
        SystemRole("RolesAdmin");
        var role = Seed(_child);

        var act = () => Writes().ManageAsync(Context(), RoleManageAction.Edit, id: role.Id, hours: hours);

        await act.Should().ThrowAsync<McpException>();
        role.EstimatedHours.Should().Be(40);
    }

    [HumansFact]
    public async Task Edit_OccupiedSlots_RefusesShrinking()
    {
        SystemRole("RolesAdmin");
        var role = Seed(_child);
        role.Assignments.Add(new RoleAssignment { Id = Guid.NewGuid(), RoleId = role.Id, UserId = Guid.NewGuid(), Slot = 1 });

        var act = () => Writes().ManageAsync(Context(), RoleManageAction.Edit, id: role.Id, slots: 1);

        await act.Should().ThrowAsync<McpException>();
        role.SlotCount.Should().Be(2);
    }
}