using Humans.Base.Controllers;
using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Tasks.Authorization;
using Humans.Tasks.Domain;
using Humans.Tasks.Models;
using Humans.Tasks.Services;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Tasks.Controllers;

[Authorize]
[Route("Tasks")]
internal sealed class TasksController(
    ITaskService tasks,
    IPermissionService permissions,
    ITeamService teams,
    ISettingsService settings,
    IUserService userService,
    IAuthorizationService authorization,
    IStringLocalizer<TasksResource> localizer,
    ILogger<TasksController> logger) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] TaskListFilter filter)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();

        var all = await tasks.GetTasksAsync();
        var listed = tasks.Listed(all, filter.ToScope()).Where(access.CanSee).ToList();
        var teamChoices = TeamsOf(listed);
        var statuses = TaskRowFilter.StatusChoices(withFinished: true);
        filter.DropUnoffered(teamChoices, statuses);
        var visible = TaskRowOrder.Order(listed.Where(filter.Matches)).ToList();
        return View(new TaskListViewModel(
            visible, await EventsAsync(currentEventId: null), filter, await ManagedTeamsAsync(access, currentTeamId: null),
            teamChoices, statuses, access.PlacesOn(visible), access.BlockersOn(visible, all)));
    }

    [HttpGet("Open")]
    public async Task<IActionResult> Open([FromQuery] TaskRowFilter filter)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();

        var all = await tasks.GetTasksAsync();
        var open = tasks.Listed(all)
            .Where(t => access.CanSee(t) && !t.IsFinished && t.OpenSlots > 0)
            .ToList();
        var teamChoices = TeamsOf(open);
        var statuses = TaskRowFilter.StatusChoices(withFinished: false);
        filter.DropUnoffered(teamChoices, statuses);
        var shown = TaskRowOrder.Order(open.Where(filter.Matches)).ToList();
        return View(new OpenBoardViewModel(
            shown, open.Sum(t => t.OpenSlots), open.Count(t => t.Priority == SlotPriority.Critical), filter, teamChoices, statuses,
            access.PlacesOn(shown), access.BlockersOn(shown, all)));
    }

    /// <summary>
    /// The same visibility and filters as the lists; a team's own view is the team filter, kept for a team the viewer
    /// can see even when it has nothing listed, so its tasks page's link lands on its empty timeline.
    /// </summary>
    [HttpGet("Timeline")]
    public async Task<IActionResult> Timeline([FromQuery] TaskListFilter filter)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();

        var all = await tasks.GetTasksAsync();
        var listed = tasks.Listed(all, filter.ToScope()).Where(access.CanSee).ToList();
        var teamChoices = TeamsOf(listed);
        if (filter.Team is { } teamId && teamChoices.All(t => t.Id != teamId)
            && await teams.GetTeamAsync(teamId) is { Slug.Length: > 0 } team
            && access.CanSeeTeam(team.Id, team.IsHidden, all.Where(t => t.Owner.Id == team.Id)))
        {
            teamChoices =
            [
                .. teamChoices.Append(new TeamChoice(team.Id, team.Name, team.Slug))
                    .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            ];
        }

        var statuses = TaskRowFilter.StatusChoices(withFinished: true);
        filter.Undated = false;
        filter.DropUnoffered(teamChoices, statuses);
        var shown = TaskRowOrder.Order(listed.Where(filter.Matches)).ToList();
        return View(new TimelinePageViewModel(
            filter, await EventsAsync(currentEventId: null), teamChoices, statuses, TaskTimeline.Build(shown, all, access.CanSee)));
    }

    [HttpGet("Team/{slug}")]
    public async Task<IActionResult> Team(string slug, [FromQuery] TaskListFilter filter)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();
        if (await FindTeamAsync(slug) is not { } team) return NotFound();

        var all = await tasks.GetTasksAsync();
        if (!access.CanSeeTeam(team.Id, team.IsHidden, all.Where(t => t.Owner.Id == team.Id))) return NotFound();

        var addForm = new TaskForm { TeamId = team.Id, EventId = settings.GetActiveEventSettings()?.Id };
        return View(await TeamPageAsync(team, access, all, filter, addForm));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();
        if (await tasks.GetTaskAsync(id) is not { } task || !access.CanSee(task)) return NotFound();

        return View(await TaskPageAsync(task, access, TaskForm.From(task), editOpen: false));
    }

    [HttpPost("Team/{slug}/Add")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string slug, TaskForm form)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();
        if (await FindTeamAsync(slug) is not { } team) return NotFound();
        if (!access.Manages(team.Id) || form.TeamId != team.Id) return Forbid();

        var result = ModelState.IsValid ? await tasks.CreateAsync(form.ToInput(), access.UserId) : Unreadable();
        if (!result.Succeeded)
        {
            SetError(result.Refusal!);
            return View(nameof(Team), await TeamPageAsync(team, access, await tasks.GetTasksAsync(), new TaskListFilter(), form));
        }

        SetSuccess(localizer["Tasks_Added", result.Task!.Title].Value);
        return RedirectToAction(nameof(Details), new { id = result.Task.Id });
    }

    [HttpPost("{id:guid}/Edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Guid id, TaskForm form)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();
        if (await tasks.GetTaskAsync(id) is not { } task || !access.CanSee(task)) return NotFound();
        if (!access.Manages(task) || (form.TeamId != task.Owner.Id && !access.CanMove(task, form.TeamId))) return Forbid();

        var result = ModelState.IsValid ? await tasks.UpdateAsync(id, form.ToInput(), access.UserId) : Unreadable();
        if (!result.Succeeded)
        {
            SetError(result.Refusal!);
            return View(nameof(Details), await TaskPageAsync(task, access, form, editOpen: true));
        }

        SetSuccess(localizer["Tasks_Saved", result.Task!.Title].Value);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost("{id:guid}/Status")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(Guid id, StatusForm form)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();
        if (await tasks.GetTaskAsync(id) is not { } task || !access.CanSee(task)) return NotFound();
        if (!access.CanSetStatus(task, form.Status)) return Forbid();

        var result = ModelState.IsValid ? await tasks.SetStatusAsync(id, form.Status, form.BlockedNote, access.UserId) : Unreadable();
        if (!result.Succeeded)
        {
            SetError(result.Refusal!);
            return View(nameof(Details), await TaskPageAsync(task, access, TaskForm.From(task), editOpen: false, form));
        }

        SetSuccess(localizer["Tasks_StatusChanged"].Value);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost("{id:guid}/Assign")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Assign(Guid id, Guid userId) =>
        await ChangeAsync(id, (task, access) => access.Manages(task),
            access => tasks.AssignAsync(id, userId, access.UserId), _ => "Tasks_Assigned");

    [HttpPost("{id:guid}/Unassign")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unassign(Guid id, Guid userId) =>
        await ChangeAsync(id, (task, access) => access.Manages(task),
            access => tasks.UnassignAsync(id, userId, access.UserId), _ => "Tasks_Unassigned");

    [HttpPost("{id:guid}/Waits/Add")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddDependency(Guid id, Guid dependsOn) =>
        await ChangeAsync(id, (task, access) => access.Manages(task), async access =>
            await tasks.GetTaskAsync(dependsOn) is { } other && access.CanSee(other)
                ? await tasks.AddDependencyAsync(id, dependsOn, access.UserId)
                : new TaskResult(Refusal: localizer["Tasks_Refusal_NoTask"].Value), _ => "Tasks_DependencyAdded");

    [HttpPost("{id:guid}/Waits/Remove")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveDependency(Guid id, Guid dependsOn) =>
        await ChangeAsync(id, (task, access) => access.Manages(task),
            access => tasks.RemoveDependencyAsync(id, dependsOn, access.UserId), _ => "Tasks_DependencyRemoved");

    // Claim, release and withdraw only ever act on the signed-in person, so seeing the task is the whole check; the
    // service refuses a full, finished or already-held task in words, which a stale page needs more than a 403.
    [HttpPost("{id:guid}/Claim")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Claim(Guid id, string? returnUrl) =>
        await ChangeAsync(id, (_, _) => true, access => tasks.ClaimAsync(id, access.UserId),
            task => task.NeedsApproval ? "Tasks_Requested" : "Tasks_Claimed", returnUrl);

    [HttpPost("{id:guid}/Release")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Release(Guid id, string? returnUrl) =>
        await ChangeAsync(id, (_, _) => true, access => tasks.ReleaseAsync(id, access.UserId), _ => "Tasks_Released", returnUrl);

    [HttpPost("{id:guid}/Withdraw")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Withdraw(Guid id, string? returnUrl) =>
        await ChangeAsync(id, (_, _) => true, access => tasks.WithdrawRequestAsync(id, access.UserId), _ => "Tasks_Withdrawn", returnUrl);

    [HttpPost("{id:guid}/Approve")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(Guid id, Guid userId, string? returnUrl) =>
        await ChangeAsync(id, (task, access) => access.Manages(task),
            access => tasks.ApproveRequestAsync(id, userId, access.UserId), _ => "Tasks_Approved", returnUrl);

    [HttpPost("{id:guid}/Decline")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Decline(Guid id, Guid userId, string? reason, string? returnUrl) =>
        await ChangeAsync(id, (task, access) => access.Manages(task),
            access => tasks.DeclineRequestAsync(id, userId, reason, access.UserId), _ => "Tasks_Declined", returnUrl);

    [HttpPost("{id:guid}/Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();
        if (await tasks.GetTaskAsync(id) is not { } task || !access.CanSee(task)) return NotFound();
        if (!access.Manages(task)) return Forbid();

        var result = await tasks.DeleteAsync(id, access.UserId);
        if (!result.Succeeded)
        {
            SetError(result.Refusal!);
            return RedirectToAction(nameof(Details), new { id });
        }

        SetSuccess(localizer["Tasks_Deleted", task.Title].Value);
        return RedirectToAction(nameof(Team), new { slug = task.TeamSlug.Length > 0 ? task.TeamSlug : task.Owner.Id.ToString() });
    }

    /// <summary>The message may take the task's title as <c>{0}</c>. A write posted from a list goes back to that list when <paramref name="returnUrl"/> is local.</summary>
    private async Task<IActionResult> ChangeAsync(
        Guid id,
        Func<TaskInfo, TasksAccess, bool> allowed,
        Func<TasksAccess, Task<TaskResult>> change,
        Func<TaskInfo, string> successKey,
        string? returnUrl = null)
    {
        if (await AccessAsync() is not { } access) return Unauthorized();
        if (await tasks.GetTaskAsync(id) is not { } task || !access.CanSee(task)) return NotFound();
        if (!allowed(task, access)) return Forbid();

        var result = await change(access);
        if (result.Succeeded) SetSuccess(localizer[successKey(task), task.Title].Value);
        else SetError(result.Refusal!);
        return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl!) : RedirectToAction(nameof(Details), new { id });
    }

    private Task<TasksAccess?> AccessAsync() => TasksAccess.ForAsync(User, permissions, authorization);

    /// <summary>A field that did not bind (a malformed date or event id) would otherwise reach the service as "none".</summary>
    private TaskResult Unreadable()
    {
        var fields = string.Join(", ", ModelState
            .Where(e => e.Value?.Errors.Count > 0)
            .Select(e => e.Key[(e.Key.LastIndexOf('.') + 1)..] switch
            {
                nameof(TaskForm.StartDate) => localizer["Tasks_Form_Start"].Value,
                nameof(TaskForm.DueDate) => localizer["Tasks_Form_Due"].Value,
                nameof(TaskForm.EventId) => localizer["Tasks_Form_Event"].Value,
                nameof(TaskForm.TeamId) => localizer["Tasks_Form_Team"].Value,
                nameof(TaskForm.SlotCount) => localizer["Tasks_Form_Slots"].Value,
                nameof(TaskForm.Priority) => localizer["Tasks_Form_Priority"].Value,
                "Status" => localizer["Tasks_Col_Status"].Value,
                var field => field
            }));
        logger.LogWarning("Task form refused because these fields did not bind: {Fields}", fields);
        return new(Refusal: localizer["Tasks_Refusal_Unreadable", fields].Value);
    }

    private async Task<TeamPageViewModel> TeamPageAsync(
        TeamInfo team, TasksAccess access, IReadOnlyList<TaskInfo> all, TaskListFilter filter, TaskForm addForm)
    {
        var statuses = TaskRowFilter.StatusChoices(withFinished: true);
        filter.DropUnoffered(teams: null, statuses);
        var listed = TaskRowOrder.Order(tasks.Listed(all, filter.ToScope())
                .Where(t => t.Owner.Id == team.Id && access.CanSee(t) && filter.MatchesWithinTeam(t)))
            .ToList();
        var canAdd = access.CanAddTo(team);
        return new TeamPageViewModel(
            team.Id, team.Name, team.Slug, listed, filter, canAdd, addForm, await EventsAsync(addForm.EventId), statuses,
            access.PlacesOn(listed), access.BlockersOn(listed, all),
            access.Manages(team.Id) ? RequestsOn(all.Where(t => t.Owner.Id == team.Id)) : []);
    }

    private async Task<TaskPageViewModel> TaskPageAsync(
        TaskInfo task, TasksAccess access, TaskForm editForm, bool editOpen, StatusForm? statusForm = null)
    {
        var all = await tasks.GetTasksAsync();
        var visibleById = all.Where(access.CanSee).ToDictionary(t => t.Id);
        var canManage = access.Manages(task);
        var waitingOn = task.WaitingOn
            .Select(l => visibleById.ContainsKey(l.Id) ? new DependencyRow(l.Id, l.Title, l.Status) : new DependencyRow(l.Id, null, null))
            .OrderBy(r => r.Title is null)
            .ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var choices = canManage
            ? visibleById.Values
                .Where(t => t.Id != task.Id && task.WaitingOn.All(l => l.Id != t.Id))
                .OrderBy(t => t.TeamName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(t => new DependencyChoice(t.Id, $"{t.TeamName}: {t.Title}"))
                .ToList()
            : [];
        var teamChoices = canManage ? await ManagedTeamsAsync(access, task.Owner.Id) : [];

        return new TaskPageViewModel(
            task,
            canManage,
            [.. Enum.GetValues<TaskItemStatus>().Where(s => access.CanSetStatus(task, s))],
            waitingOn,
            choices,
            editForm,
            editOpen,
            teamChoices,
            canManage ? await EventsAsync(task.EventId) : [],
            statusForm ?? new StatusForm { Status = task.Status, BlockedNote = task.BlockedNote },
            access.PlaceOn(task),
            canManage ? RequestsOn([task]) : []);
    }

    /// <summary>The teams the listed tasks belong to, for the team filter.</summary>
    private static IReadOnlyList<TeamChoice> TeamsOf(IEnumerable<TaskInfo> listed) =>
    [
        .. listed
            .Where(t => t.TeamSlug.Length > 0)
            .DistinctBy(t => t.Owner.Id)
            .OrderBy(t => t.TeamName, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => new TeamChoice(t.Owner.Id, t.TeamName, t.TeamSlug))
    ];

    /// <summary>Waiting requests, oldest first.</summary>
    private static IReadOnlyList<RequestRow> RequestsOn(IEnumerable<TaskInfo> onTasks) =>
    [
        .. onTasks
            .SelectMany(t => t.WaitingRequests.Select(a => (Task: t, Assignment: a)))
            .OrderBy(r => r.Assignment.CreatedAt)
            .Select(r => new RequestRow(r.Task, r.Assignment.UserId))
    ];

    /// <summary>Teams that can hold tasks and that the person manages, plus the task's own team so the form never drops it.</summary>
    private async Task<IReadOnlyList<TeamChoice>> ManagedTeamsAsync(TasksAccess access, Guid? currentTeamId) =>
    [
        .. (await teams.GetTeamsAsync()).Values
        .Where(t => t.Id == currentTeamId || access.CanAddTo(t))
        .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
        .Select(t => new TeamChoice(t.Id, t.Name, t.Slug))
    ];

    /// <summary>Events a task can be tied to: every one not withdrawn, plus the one the task already has.</summary>
    private async Task<IReadOnlyList<EventOption>> EventsAsync(Guid? currentEventId) =>
    [
        .. (await settings.GetAllEventSettingsAsync())
        .Where(e => e.Status != EventSettingsStatus.Deleted || e.Id == currentEventId)
        .OrderByDescending(e => e.GateOpeningDate)
        .Select(e => new EventOption(e.Id, e.EventName))
    ];

    /// <summary>The slug, the custom slug or the team id.</summary>
    private async Task<TeamInfo?> FindTeamAsync(string slug) =>
        await teams.GetTeamBySlugAsync(slug)
        ?? (Guid.TryParse(slug, out var id) ? await teams.GetTeamAsync(id) : null);
}
