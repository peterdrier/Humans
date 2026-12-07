using System.Reflection;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Tasks.Authorization;
using Humans.Tasks.Contracts;
using Humans.Tasks.Domain;
using Humans.Tasks.Mcp;
using Humans.Tasks.Services;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using Xunit;

namespace Humans.Tasks.Tests;

/// <summary>The MCP tools' deny paths and happy paths, over the real service, an in-memory repository and the real policies.</summary>
public sealed class TasksMcpToolTests
{
    private readonly TaskTestKit _kit = new();
    private readonly Guid _me = Guid.NewGuid();

    /// <summary>Who may manage which teams, as <c>IPermissionService</c> answers it.</summary>
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();

    public TasksMcpToolTests() =>
        _kit.Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                call.Arg<IEnumerable<Guid>>().Distinct().ToDictionary(id => id, id => UserFixtures.MakeUserInfo(id))));

    private static readonly Func<IPermissionService, IAuthorizationService> BuildAuthorization = permissions =>
        new ServiceCollection()
            .AddLogging()
            .AddAuthorizationCore(o => ((ISectionPolicies)new Section()).AddPolicies(o))
            .AddSingleton<IAuthorizationHandler>(new TasksManagerHandler(permissions))
            .BuildServiceProvider()
            .GetRequiredService<IAuthorizationService>();

    private static ClaimsPrincipal Principal(Guid id, params string[] roles) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim(RoleChecks.UserStateClaimType, nameof(UserState.Active)),
            .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));

    private static RequestContext<CallToolRequestParams> Context(ClaimsPrincipal user) =>
        new(Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" }) { User = user };

    private RequestContext<CallToolRequestParams> Human(params string[] roles) => As([], roles);

    private RequestContext<CallToolRequestParams> Manager(params Guid[] teams) => As(teams);

    private RequestContext<CallToolRequestParams> As(Guid[] manages, string[]? roles = null)
    {
        _permissions.GetOwnersAsync(_me, TasksPermissions.Manage, Arg.Any<CancellationToken>())
            .Returns([.. manages.Select(id => new Owner(TeamOwner.Kind, id))]);
        return Context(Principal(_me, roles ?? []));
    }

    private TasksMcpKit NewKit() => new(
        _kit.Service, _permissions, BuildAuthorization(_permissions), _kit.Teams, _kit.Settings, _kit.Users);

    private TasksTool Reads() => new(NewKit(), _kit.Service);

    private TaskMemberTool Members() => new(NewKit(), _kit.Service);

    private TaskManagerTool Managers() => new(NewKit(), _kit.Service);

    private async Task<TaskInfo> TaskOnAsync(Guid team, bool hidden = false, Guid? confirmed = null, int slots = 1, bool needsApproval = false)
    {
        var task = await _kit.CreateAsync(TaskTestKit.Input(team, hidden: hidden, slots: slots, needsApproval: needsApproval));
        if (confirmed is { } userId)
            (await _kit.Service.AssignAsync(task.Id, userId, _kit.Actor)).Succeeded.Should().BeTrue();
        return task;
    }

    private async Task<TaskInfo> StoredAsync(Guid id) => (await _kit.Service.GetTaskAsync(id))!;

    // ---- who sees which tool

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ManagerPolicy_AdmitsOnlyThoseManagingATeam(bool manages, bool admitted)
    {
        var context = manages ? Manager(TaskTestKit.Art) : Human();

        var result = await BuildAuthorization(_permissions).AuthorizeAsync(context.User!, TasksManagerPolicy.Name);

        result.Succeeded.Should().Be(admitted);
    }

    [HumansFact]
    public async Task ManagerPolicy_PermissionOnANonTeamOwner_Refused()
    {
        _permissions.GetOwnersAsync(_me, TasksPermissions.Manage, Arg.Any<CancellationToken>()).Returns([new Owner("Camp", Guid.NewGuid())]);

        var result = await BuildAuthorization(_permissions).AuthorizeAsync(Principal(_me), TasksManagerPolicy.Name);

        result.Succeeded.Should().BeFalse();
    }

    [HumansFact]
    public void Tools_OnlyManagerToolsNeedThePolicy()
    {
        Policy(typeof(TasksTool)).Should().BeNull();
        Policy(typeof(TaskMemberTool)).Should().BeNull();
        Policy(typeof(TaskManagerTool)).Should().Be(TasksManagerPolicy.Name);
        typeof(TasksTool).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(TaskMemberTool).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();

        static string? Policy(Type tool) => tool.GetCustomAttribute<AuthorizeAttribute>()?.Policy;
    }

    [HumansFact]
    public void Tools_OnlyTheReadsAreMarkedReadOnly()
    {
        var tools = new[] { typeof(TasksTool), typeof(TaskMemberTool), typeof(TaskManagerTool) }
            .SelectMany(t => t.GetMethods())
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>())
            .OfType<McpServerToolAttribute>()
            .ToList();

        tools.Where(t => t.ReadOnly).Select(t => t.Name).Should().BeEquivalentTo("tasks", "task");
        tools.Select(t => t.Name).Should().OnlyHaveUniqueItems();
    }

    // ---- reads

    [HumansFact]
    public async Task Get_HiddenTaskForANonViewer_IsNotFound()
    {
        var hidden = await TaskOnAsync(TaskTestKit.Production, hidden: true);

        var act = () => Reads().GetAsync(Human(), hidden.Id);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("No such task.");
    }

    [HumansFact]
    public async Task Get_HiddenTaskForItsManager_IsShown()
    {
        var hidden = await TaskOnAsync(TaskTestKit.Production, hidden: true);

        var view = await Reads().GetAsync(Manager(TaskTestKit.Production), hidden.Id);

        view.Task.Id.Should().Be(hidden.Id);
        view.Task.Hidden.Should().BeTrue();
    }

    [HumansFact]
    public async Task List_HiddenTask_LeftOutForANonViewer()
    {
        var visible = await TaskOnAsync(TaskTestKit.Production);
        await TaskOnAsync(TaskTestKit.Production, hidden: true);

        (await Reads().ListAsync(Human())).Select(r => r.Id).Should().Equal(visible.Id);
    }

    [HumansFact]
    public async Task List_HiddenTask_ShownToATasksAdmin()
    {
        var visible = await TaskOnAsync(TaskTestKit.Production);
        var hidden = await TaskOnAsync(TaskTestKit.Production, hidden: true);

        (await Reads().ListAsync(Human(TasksSystemRoles.TasksAdmin))).Select(r => r.Id)
            .Should().BeEquivalentTo([visible.Id, hidden.Id]);
    }

    [HumansFact]
    public async Task List_HiddenTeam_NoSuchTeam()
    {
        await TaskOnAsync(TaskTestKit.HiddenTeam);

        var act = () => Reads().ListAsync(Human(), team: "secret");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("No such team.");
    }

    [HumansFact]
    public async Task List_Filters_MineOpenSlotsTeam()
    {
        var mine = await TaskOnAsync(TaskTestKit.Production, confirmed: _me, slots: 2);
        var full = await TaskOnAsync(TaskTestKit.Art, confirmed: Guid.NewGuid());
        var open = await TaskOnAsync(TaskTestKit.Art);
        var context = Human();

        (await Reads().ListAsync(context, mine: true)).Select(r => r.Id).Should().Equal(mine.Id);
        (await Reads().ListAsync(context, openSlotsOnly: true)).Select(r => r.Id).Should().BeEquivalentTo([mine.Id, open.Id]);
        (await Reads().ListAsync(context, team: "art")).Select(r => r.Id).Should().BeEquivalentTo([full.Id, open.Id]);
        (await Reads().ListAsync(context, team: TaskTestKit.Art.ToString(), openSlotsOnly: true)).Select(r => r.Id).Should().Equal(open.Id);
    }

    [HumansFact]
    public async Task Get_WaitingOnUnseenTask_ShowsHiddenTask()
    {
        var secret = await TaskOnAsync(TaskTestKit.Production, hidden: true);
        var plain = await TaskOnAsync(TaskTestKit.Production);
        var waiting = await TaskOnAsync(TaskTestKit.Production);
        (await _kit.Service.AddDependencyAsync(waiting.Id, secret.Id, _kit.Actor)).Succeeded.Should().BeTrue();
        (await _kit.Service.AddDependencyAsync(waiting.Id, plain.Id, _kit.Actor)).Succeeded.Should().BeTrue();

        var view = await Reads().GetAsync(Human(), waiting.Id);

        view.WaitingOn.Should().ContainSingle(w => w.Id == secret.Id).Which.Should().Match<TaskWait>(w => w.Title == "hidden task" && w.Status == null);
        view.WaitingOn.Should().ContainSingle(w => w.Id == plain.Id).Which.Title.Should().Be(plain.Title);
    }

    [HumansFact]
    public async Task Get_Requests_HiddenFromANonManager()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: Guid.NewGuid(), slots: 2, needsApproval: true);
        (await _kit.Service.ClaimAsync(task.Id, Guid.NewGuid())).Succeeded.Should().BeTrue();

        var view = await Reads().GetAsync(Human(), task.Id);

        view.People.Should().ContainSingle().Which.Confirmed.Should().BeTrue();
    }

    [HumansFact]
    public async Task Get_Requests_ShownToAManager()
    {
        var requester = Guid.NewGuid();
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: Guid.NewGuid(), slots: 2, needsApproval: true);
        (await _kit.Service.ClaimAsync(task.Id, requester)).Succeeded.Should().BeTrue();

        var view = await Reads().GetAsync(Manager(TaskTestKit.Production), task.Id);

        view.People.Should().ContainSingle(p => !p.Confirmed).Which.UserId.Should().Be(requester);
    }

    [HumansFact]
    public async Task Get_Dates_AreIsoText()
    {
        var created = await _kit.Service.CreateAsync(TaskTestKit.Input(
            start: new TaskDateInput(false, new NodaTime.LocalDate(2027, 2, 3)),
            due: new TaskDateInput(true, new NodaTime.LocalDate(2027, 3, 12)), eventId: TaskTestKit.Spring), _kit.Actor);

        var view = await Reads().GetAsync(Human(), created.Task!.Id);

        view.Task.Start.Should().Be("2027-02-03");
        view.Task.Due.Should().Be("2027-03-12");
        view.DueRelative.Should().BeTrue();
        view.StartRelative.Should().BeFalse();
    }

    // ---- member writes

    [HumansFact]
    public async Task Claim_VisibleTask_TakesPlaceAsCaller()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var view = await Members().ClaimAsync(Human(), task.Id);

        view.Task.Place.Should().Be("Confirmed");
        (await StoredAsync(task.Id)).Assignments.Should().ContainSingle(a => a.UserId == _me && a.IsConfirmed);
        _kit.Audit.ReceivedCalls().Should().Contain(c => c.GetArguments().Contains(_me));
    }

    [HumansFact]
    public async Task Claim_HiddenTaskTheCallerCannotSee_IsNotFound()
    {
        var hidden = await TaskOnAsync(TaskTestKit.Production, hidden: true);

        var act = () => Members().ClaimAsync(Human(), hidden.Id);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("No such task.");
        (await StoredAsync(hidden.Id)).Assignments.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Claim_NeedingApproval_MakesARequest()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, needsApproval: true);

        (await Members().ClaimAsync(Human(), task.Id)).Task.Place.Should().Be("Requested");
    }

    [HumansFact]
    public async Task Withdraw_OwnRequest_TakesItBack()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, needsApproval: true);
        (await _kit.Service.ClaimAsync(task.Id, _me)).Succeeded.Should().BeTrue();

        (await Members().WithdrawAsync(Human(), task.Id)).Task.Place.Should().Be("CanClaim");
    }

    [HumansFact]
    public async Task Claim_FullTask_PassesTheServicesRefusalOn()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: Guid.NewGuid());

        var act = () => Members().ClaimAsync(Human(), task.Id);

        await act.Should().ThrowAsync<McpException>();
        (await StoredAsync(task.Id)).Assignments.Should().NotContain(a => a.UserId == _me);
    }

    [HumansFact]
    public async Task Release_OwnPlace_GivesItBack()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: _me);

        var view = await Members().ReleaseAsync(Human(), task.Id);

        view.People.Should().BeEmpty();
    }

    [HumansFact]
    public async Task SetStatus_ConfirmedPerson_MaySetProgress()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: _me);

        var view = await Members().SetStatusAsync(Human(), task.Id, TaskItemStatus.InProgress);

        view.Task.Status.Should().Be(nameof(TaskItemStatus.InProgress));
        (await StoredAsync(task.Id)).Status.Should().Be(TaskItemStatus.InProgress);
    }

    [HumansFact]
    public async Task SetStatus_ConfirmedPersonCancelling_IsRefused()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: _me);

        var act = () => Members().SetStatusAsync(Human(), task.Id, TaskItemStatus.Cancelled);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        (await StoredAsync(task.Id)).Status.Should().Be(TaskItemStatus.Todo);
    }

    [HumansFact]
    public async Task SetStatus_MemberNotOnTheTask_IsRefused()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var act = () => Members().SetStatusAsync(Human(), task.Id, TaskItemStatus.Done);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        (await StoredAsync(task.Id)).Status.Should().Be(TaskItemStatus.Todo);
    }

    [HumansFact]
    public async Task SetStatus_BlockedWithoutNote_PassesRefusalOn()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: _me);

        var act = () => Members().SetStatusAsync(Human(), task.Id, TaskItemStatus.Blocked);

        await act.Should().ThrowAsync<McpException>();
        (await StoredAsync(task.Id)).Status.Should().Be(TaskItemStatus.Todo);
    }

    [HumansFact]
    public async Task SetStatus_BlockedWithNote_KeepsTheNote()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: _me);

        var view = await Members().SetStatusAsync(Human(), task.Id, TaskItemStatus.Blocked, "Waiting for paint");

        view.BlockedNote.Should().Be("Waiting for paint");
    }

    // ---- manager writes

    [HumansFact]
    public async Task Edit_ByNonManager_Refused()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var act = () => Managers().EditAsync(Human(), task.Id, title: "Hijacked");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        (await StoredAsync(task.Id)).Title.Should().Be(task.Title);
    }

    [HumansFact]
    public async Task Edit_ByAManagerOfAnotherTeam_IsRefused()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var act = () => Managers().EditAsync(Manager(TaskTestKit.Art), task.Id, title: "Hijacked");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
    }

    [HumansFact]
    public async Task Edit_HiddenTaskForNonViewer_NotFound()
    {
        var hidden = await TaskOnAsync(TaskTestKit.Production, hidden: true);

        var act = () => Managers().EditAsync(Manager(TaskTestKit.Art), hidden.Id, title: "x");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("No such task.");
    }

    [HumansFact]
    public async Task Edit_Partial_KeepsEveryFieldNotGiven()
    {
        var created = await _kit.Service.CreateAsync(TaskTestKit.Input(
            title: "Build the bar", eventId: TaskTestKit.Spring, slots: 3, needsApproval: true, reason: "Training",
            hidden: true, description: "Wood and nails",
            due: new TaskDateInput(true, new NodaTime.LocalDate(2027, 3, 12))), _kit.Actor);
        var task = created.Task!;

        var view = await Managers().EditAsync(Manager(TaskTestKit.Production), task.Id, title: "Build the big bar");

        view.Task.Title.Should().Be("Build the big bar");
        var stored = await StoredAsync(task.Id);
        stored.Should().BeEquivalentTo(task with { Title = "Build the big bar" }, o => o.Excluding(t => t.Assignments).Excluding(t => t.WaitingOn));
        view.Task.Slots.Should().Be(3);
        view.Task.NeedsApproval.Should().BeTrue();
        view.Task.Hidden.Should().BeTrue();
        view.Task.Due.Should().Be("2027-03-12");
        view.DueRelative.Should().BeTrue();
        view.Description.Should().Be("Wood and nails");
        view.ApprovalReason.Should().Be("Training");
        view.EventId.Should().Be(TaskTestKit.Spring);
    }

    [HumansFact]
    public async Task Edit_EmptyText_ClearsIt()
    {
        var created = await _kit.Service.CreateAsync(TaskTestKit.Input(eventId: TaskTestKit.Spring, description: "Notes"), _kit.Actor);

        var view = await Managers().EditAsync(
            Manager(TaskTestKit.Production), created.Task!.Id, description: "", @event: "none", due: "2027-05-01");

        view.Description.Should().BeNull();
        view.EventId.Should().BeNull();
        view.Task.Due.Should().Be("2027-05-01");
    }

    [HumansFact]
    public async Task Edit_NonIsoDate_Refused()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var act = () => Managers().EditAsync(Manager(TaskTestKit.Production), task.Id, due: "1 May");

        await act.Should().ThrowAsync<McpException>();
    }

    [HumansFact]
    public async Task Edit_MovingTeams_NeedsToManageBoth()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var refused = () => Managers().EditAsync(Manager(TaskTestKit.Production), task.Id, team: "art");
        var moved = await Managers().EditAsync(Manager(TaskTestKit.Production, TaskTestKit.Art), task.Id, team: "art");

        (await refused.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        moved.Task.TeamSlug.Should().Be("art");
    }

    [HumansFact]
    public async Task Add_ManagedTeam_CreatesAsTheCaller()
    {
        var view = await Managers().AddAsync(
            Manager(TaskTestKit.Production), "production", "Paint the gate", due: "2027-03-01", priority: SlotPriority.Critical, slots: 2);

        view.Task.Should().Match<TaskRow>(t => t.Team == "Production" && t.Priority == "Critical" && t.Slots == 2 && t.Due == "2027-03-01");
        view.EventId.Should().Be(TaskTestKit.Spring);
        _kit.Audit.ReceivedCalls().Should().Contain(c => c.GetArguments().Contains(_me));
    }

    [HumansFact]
    public async Task Add_UnmanagedTeam_Refused()
    {
        var act = () => Managers().AddAsync(Manager(TaskTestKit.Production), "art", "Paint the gate");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
    }

    [HumansFact]
    public async Task Add_ByANonManager_IsRefused()
    {
        var act = () => Managers().AddAsync(Human(), "production", "Paint the gate");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        (await _kit.Service.GetTasksAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Delete_ByNonManager_Refused()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var act = () => Managers().DeleteAsync(Human(), task.Id);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        (await _kit.Service.GetTaskAsync(task.Id)).Should().NotBeNull();
    }

    [HumansFact]
    public async Task Delete_ByManager_Removes()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var removed = await Managers().DeleteAsync(Manager(TaskTestKit.Production), task.Id);

        removed.Id.Should().Be(task.Id);
        (await _kit.Service.GetTaskAsync(task.Id)).Should().BeNull();
    }

    [HumansFact]
    public async Task Assign_BurnerName_FindsThePerson()
    {
        var sam = Guid.NewGuid();
        var task = await TaskOnAsync(TaskTestKit.Production, slots: 2);
        _kit.Users.SearchUsersAsync("Sam", PersonSearchFields.Name, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([new HumanSearchResult(sam, "Sam", null, null, null, null, 1)]);

        var view = await Managers().AssignAsync(Manager(TaskTestKit.Production), task.Id, "Sam");

        view.People.Should().ContainSingle().Which.UserId.Should().Be(sam);
    }

    [HumansFact]
    public async Task Assign_AmbiguousName_ListsCandidates()
    {
        var task = await TaskOnAsync(TaskTestKit.Production, slots: 2);
        _kit.Users.SearchUsersAsync("Alex", PersonSearchFields.Name, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([new HumanSearchResult(Guid.NewGuid(), "Alex A", null, null, null, null, 1), new HumanSearchResult(Guid.NewGuid(), "Alex B", null, null, null, null, 1)]);

        var act = () => Managers().AssignAsync(Manager(TaskTestKit.Production), task.Id, "Alex");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("Which one?*Alex A*Alex B*");
    }

    [HumansFact]
    public async Task Assign_ByNonManager_SkipsPersonLookup()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);

        var act = () => Managers().AssignAsync(Human(), task.Id, "Sam");

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        await _kit.Users.DidNotReceiveWithAnyArgs().SearchUsersAsync(default!, default, default, default);
    }

    [HumansFact]
    public async Task Unassign_ByAManager_TakesThePersonOff()
    {
        var person = Guid.NewGuid();
        var task = await TaskOnAsync(TaskTestKit.Production, confirmed: person);

        var view = await Managers().UnassignAsync(Manager(TaskTestKit.Production), task.Id, person);

        view.People.Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddWait_UnseenTask_NoSuchTask()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);
        var secret = await TaskOnAsync(TaskTestKit.Art, hidden: true);

        var act = () => Managers().AddWaitAsync(Manager(TaskTestKit.Production), task.Id, secret.Id);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("No such task.");
    }

    [HumansFact]
    public async Task RemoveWait_AfterAdd_ClearsIt()
    {
        var task = await TaskOnAsync(TaskTestKit.Production);
        var other = await TaskOnAsync(TaskTestKit.Art);
        var context = Manager(TaskTestKit.Production);

        var added = await Managers().AddWaitAsync(context, task.Id, other.Id);
        var removed = await Managers().RemoveWaitAsync(context, task.Id, other.Id);

        added.WaitingOn.Should().ContainSingle().Which.Id.Should().Be(other.Id);
        removed.WaitingOn.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Approve_ByNonManager_Refused()
    {
        var asker = Guid.NewGuid();
        var task = await TaskOnAsync(TaskTestKit.Production, needsApproval: true);
        (await _kit.Service.ClaimAsync(task.Id, asker)).Succeeded.Should().BeTrue();

        var act = () => Managers().ApproveAsync(Human(), task.Id, asker);

        (await act.Should().ThrowAsync<McpException>()).WithMessage("You may not do that.");
        (await StoredAsync(task.Id)).Assignments.Should().ContainSingle(a => !a.IsConfirmed);
    }

    [HumansFact]
    public async Task Approve_ByManager_Confirms()
    {
        var asker = Guid.NewGuid();
        var task = await TaskOnAsync(TaskTestKit.Production, needsApproval: true);
        (await _kit.Service.ClaimAsync(task.Id, asker)).Succeeded.Should().BeTrue();

        var view = await Managers().ApproveAsync(Manager(TaskTestKit.Production), task.Id, asker);

        view.People.Should().ContainSingle(p => p.UserId == asker && p.Confirmed);
    }

    [HumansFact]
    public async Task Decline_ByManager_RemovesTheRequest()
    {
        var asker = Guid.NewGuid();
        var task = await TaskOnAsync(TaskTestKit.Production, needsApproval: true);
        (await _kit.Service.ClaimAsync(task.Id, asker)).Succeeded.Should().BeTrue();

        var view = await Managers().DeclineAsync(Manager(TaskTestKit.Production), task.Id, asker, "Full team");

        view.People.Should().BeEmpty();
    }
}
