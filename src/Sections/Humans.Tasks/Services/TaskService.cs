using Humans.Notifications.Contracts;
using Humans.Auth.Contracts;
using Humans.Tasks.Authorization;
using System.Globalization;
using System.Resources;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Tasks.Contracts;
using Humans.Tasks.Data;
using Humans.Tasks.Domain;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Tasks.Services;

/// <summary>
/// Task rules. Every write is audited here. The <see cref="ITaskService"/> writes act as the current caller and check
/// <see cref="TasksPermissions.Manage"/> themselves; the <see cref="ITaskSeeding"/> writes take the actor and check
/// nothing. Team names come from <see cref="ITeamService"/> and event names and gate
/// opening dates from <see cref="ISettingsService"/>.
/// </summary>
internal sealed class TaskService(
    ITaskRepository repository,
    ITeamService teams,
    ISettingsService settings,
    IUserService users,
    IAuditLogService audit,
    ICurrentUserContext caller,
    IPermissionService permissions,
    ISystemRoleService systemRoles,
    IEmailService email,
    TasksEmails emails,
    IClock clock,
    IStringLocalizer<TasksResource> localizer,
    ILogger<TaskService> logger) : ITaskService, ITaskSeeding, ITaskWrite, IUserDataContributor, IUserMerge, INotificationMeterContributor
{
    internal const string ExportSection = "Tasks";
    internal const string AuditSubjectType = "TaskItem";

    internal const int TitleMaxLength = 200;
    internal const int DescriptionMaxLength = 4000;
    internal const int NoteMaxLength = 500;
    internal const int ReasonMaxLength = 200;

    // Static: the erasure-coverage architecture test reads it from an uninitialized instance.
    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal) { [ExportSection] = null };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public async Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(Guid viewerId, CancellationToken ct = default)
    {
        var access = await GetAccessAsync(ct);
        if (access is null || access.UserId != viewerId || !access.IsActive) return [];
        return (await GetTasksAsync(ct)).Where(access.Manages)
            .Select(task => new NotificationMeter
            {
                Title = localizer["Tasks_Todo_Requests_Action"],
                Count = task.WaitingRequests.Count(),
                ActionUrl = $"/Tasks/{task.Id}",
                Audience = localizer["Tasks_Work_Manager", task.TeamName],
                Priority = 3
            }).Where(meter => meter.Count > 0).ToList();
    }

    public async Task<IReadOnlyList<TaskInfo>> GetTasksAsync(CancellationToken ct = default)
    {
        var visible = await VisibleAsync(ct);
        return (await AllAsync(ct)).Where(visible).ToList();
    }

    public async Task<TasksAccess?> GetAccessAsync(CancellationToken ct = default)
    {
        if (caller.UserId is not { } me)
            return null;

        var roles = await systemRoles.GetActiveForUserAsync(me, ct);
        var managed = await permissions.GetOwnersAsync(TasksPermissions.Manage, ct);
        return new TasksAccess(
            me,
            roles.Any(r => TasksAccess.SeesAllRoles.Contains(r.RoleName, StringComparer.Ordinal)),
            managed.Where(o => string.Equals(o.Kind, TeamOwner.Kind, StringComparison.Ordinal)).Select(o => o.Id).ToHashSet(),
            (await users.GetRawUserInfoAsync(me, ct))?.State == UserState.Active);
    }

    /// <summary>A system caller sees every task; nobody signed in sees only those not hidden.</summary>
    private async Task<Func<TaskInfo, bool>> VisibleAsync(CancellationToken ct)
    {
        if (caller.SystemName is not null)
            return _ => true;

        return await GetAccessAsync(ct) is { } access ? access.CanSee : task => !task.IsEffectivelyHidden;
    }

    private async Task<IReadOnlyList<TaskInfo>> AllAsync(CancellationToken ct)
    {
        var snapshot = await LoadAsync(ct);
        return snapshot.Tasks.Values.Select(t => ToInfo(t, snapshot)).ToList();
    }

    public IReadOnlyList<TaskInfo> Listed(IEnumerable<TaskInfo> all, TaskListScope? scope = null)
    {
        scope ??= new TaskListScope();
        var activeEventId = settings.GetActiveEventSettings()?.Id;
        return all
            .Where(t => (scope.IncludeFinished || !t.IsFinished)
                && (scope.AnyEvent
                    || (scope.EventId is { } eventId ? t.EventId == eventId : t.EventId is null || t.EventId == activeEventId)))
            .ToList();
    }

    public async Task<TaskInfo?> GetTaskAsync(Guid taskId, CancellationToken ct = default) =>
        await FindInfoAsync(taskId, ct) is { } task && (await VisibleAsync(ct))(task) ? task : null;

    Task<TaskInfo?> ITaskSeeding.GetTaskAsync(Guid taskId, CancellationToken ct) => FindInfoAsync(taskId, ct);

    private async Task<TaskInfo?> FindInfoAsync(Guid taskId, CancellationToken ct)
    {
        var snapshot = await LoadAsync(ct);
        return snapshot.Tasks.TryGetValue(taskId, out var task) ? ToInfo(task, snapshot) : null;
    }

    public async Task<TasksAdminSummary> GetAdminSummaryAsync(CancellationToken ct = default)
    {
        var listed = Listed(await GetTasksAsync(ct));
        var rows = listed
            .GroupBy(t => t.Owner)
            .Select(g => new TeamTaskCounts(
                g.First().TeamName,
                g.First().TeamSlug,
                g.Count(),
                g.Sum(t => t.OpenSlots),
                g.Count(t => t.Status == TaskItemStatus.Blocked)))
            .ToList();
        var blocked = listed.Where(t => t.Status == TaskItemStatus.Blocked).ToList();
        return new TasksAdminSummary(rows, blocked);
    }

    // The caller's writes: who acts comes from the caller, and what they may do is checked here before the rules run.

    public async Task<TaskResult> CreateAsync(TaskInput input, CancellationToken ct = default)
    {
        var actor = caller.RequireUserId();
        await RequireManageAsync(input.TeamId, ct);
        return await CreateAsync(input, actor, ct);
    }

    public async Task<TaskResult> UpdateAsync(Guid taskId, TaskInput input, CancellationToken ct = default)
    {
        var actor = caller.RequireUserId();
        if (await FindAsync(taskId, ct) is not { } task)
            return Refuse("Tasks_Refusal_NoTask", actor, taskId);
        await RequireManageAsync(task.OwnerId, ct);
        if (input.TeamId != task.OwnerId)
            await RequireManageAsync(input.TeamId, ct);
        return await UpdateAsync(taskId, input, actor, ct);
    }

    public async Task<TaskResult> SetStatusAsync(Guid taskId, TaskItemStatus status, string? blockedNote, CancellationToken ct = default)
    {
        var actor = caller.RequireUserId();
        if (await FindAsync(taskId, ct) is not { } task)
            return Refuse("Tasks_Refusal_NoTask", actor, taskId);
        var confirmedOn = task.Assignments.Any(a => a.UserId == actor && a.State == TaskAssignmentState.Confirmed);
        if (!(confirmedOn && status != TaskItemStatus.Cancelled))
            await RequireManageAsync(task.OwnerId, ct);
        return await SetStatusAsync(taskId, status, blockedNote, actor, ct);
    }

    public async Task<TaskResult> DeleteAsync(Guid taskId, CancellationToken ct = default) =>
        await ManagedAsync(taskId, actor => DeleteAsync(taskId, actor, ct), ct);

    public async Task<TaskResult> AssignAsync(Guid taskId, Guid userId, CancellationToken ct = default) =>
        await ManagedAsync(taskId, actor => AssignAsync(taskId, userId, actor, ct), ct);

    public async Task<TaskResult> UnassignAsync(Guid taskId, Guid userId, CancellationToken ct = default) =>
        await ManagedAsync(taskId, actor => UnassignAsync(taskId, userId, actor, ct), ct);

    /// <summary>A task the caller cannot see is not there to wait on.</summary>
    public async Task<TaskResult> AddDependencyAsync(Guid taskId, Guid dependsOnTaskId, CancellationToken ct = default) =>
        await ManagedAsync(taskId, async actor => await GetTaskAsync(dependsOnTaskId, ct) is null
            ? Refuse("Tasks_Refusal_NoTask", actor, taskId)
            : await AddDependencyAsync(taskId, dependsOnTaskId, actor, ct), ct);

    public async Task<TaskResult> RemoveDependencyAsync(Guid taskId, Guid dependsOnTaskId, CancellationToken ct = default) =>
        await ManagedAsync(taskId, actor => RemoveDependencyAsync(taskId, dependsOnTaskId, actor, ct), ct);

    public async Task<TaskResult> ApproveRequestAsync(Guid taskId, Guid userId, CancellationToken ct = default) =>
        await ManagedAsync(taskId, actor => ApproveRequestAsync(taskId, userId, actor, ct), ct);

    public async Task<TaskResult> DeclineRequestAsync(Guid taskId, Guid userId, string? reason, CancellationToken ct = default) =>
        await ManagedAsync(taskId, actor => DeclineRequestAsync(taskId, userId, reason, actor, ct), ct);

    /// <summary>A task the caller cannot see cannot be claimed.</summary>
    public async Task<TaskResult> ClaimAsync(Guid taskId, CancellationToken ct = default)
    {
        var actor = caller.RequireUserId();
        return await GetTaskAsync(taskId, ct) is null
            ? Refuse("Tasks_Refusal_NoTask", actor, taskId)
            : await ClaimAsync(taskId, actor, ct);
    }

    public Task<TaskResult> ReleaseAsync(Guid taskId, CancellationToken ct = default) =>
        ReleaseAsync(taskId, caller.RequireUserId(), ct);

    public Task<TaskResult> WithdrawRequestAsync(Guid taskId, CancellationToken ct = default) =>
        WithdrawRequestAsync(taskId, caller.RequireUserId(), ct);

    public async Task<BulkLoadResult> BulkLoadAsync(BulkLoadRequest request, CancellationToken ct = default)
    {
        var actor = caller.RequireUserId();
        // An empty team id is a team the caller could not name; the rules refuse it as no such team.
        foreach (var teamId in request.Tasks.Select(t => t.TeamId).Where(id => id != Guid.Empty).Distinct())
            await RequireManageAsync(teamId, ct);
        return await BulkLoadAsync(request, actor, ct);
    }

    /// <summary>A write that needs <see cref="TasksPermissions.Manage"/> on the task's team.</summary>
    private async Task<TaskResult> ManagedAsync(Guid taskId, Func<Guid, Task<TaskResult>> write, CancellationToken ct)
    {
        var actor = caller.RequireUserId();
        if (await FindAsync(taskId, ct) is not { } task)
            return Refuse("Tasks_Refusal_NoTask", actor, taskId);
        await RequireManageAsync(task.OwnerId, ct);
        return await write(actor);
    }

    private Task RequireManageAsync(Guid teamId, CancellationToken ct) =>
        permissions.RequireAsync(TasksPermissions.Manage, TeamOwner.Of(teamId), ct);

    private async Task<TaskItem?> FindAsync(Guid taskId, CancellationToken ct) =>
        (await repository.GetAllAsync(ct)).FirstOrDefault(t => t.Id == taskId);

    // The actor's writes: the rules, with no permission check.

    public async Task<TaskResult> CreateAsync(TaskInput input, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (await TeamRefusalAsync(input.TeamId, ct) is { } teamRefusal)
            return Refuse(teamRefusal, actorUserId);
        if (InputRefusal(input) is { } refusal)
            return Refuse(refusal, actorUserId);
        if (EventRefusal(input.EventId, currentEventId: null, snapshot) is { } eventRefusal)
            return Refuse(eventRefusal, actorUserId);

        var newEvent = EventOf(input.EventId, snapshot);
        var (start, startRefusal) = ResolveDate(input.Start, currentOffset: null, oldEvent: null, newEvent);
        var (due, dueRefusal) = ResolveDate(input.Due, currentOffset: null, oldEvent: null, newEvent);
        var dateRefusal = startRefusal ?? dueRefusal ?? OrderRefusal(start, due, newEvent);
        if (dateRefusal is not null)
            return Refuse(dateRefusal, actorUserId);

        var now = clock.GetCurrentInstant();
        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            OwnerKind = TeamOwner.Kind,
            CreatedAt = now,
        };
        Apply(task, input, start, due, now);
        await repository.AddAsync(task, ct);
        snapshot.Tasks[task.Id] = task;

        await audit.LogAsync(TasksAuditActions.TaskCreated, AuditSubjectType, task.Id,
            $"Task '{task.Title}' created on {TeamName(task, snapshot)}",
            actorUserId, targetId: task.OwnerId, targetType: task.OwnerKind);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> UpdateAsync(Guid taskId, TaskInput input, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);
        if (input.TeamId != task.OwnerId && await TeamRefusalAsync(input.TeamId, ct) is { } teamRefusal)
            return Refuse(teamRefusal, actorUserId, taskId);
        if (InputRefusal(input) is { } refusal)
            return Refuse(refusal, actorUserId, taskId);
        if (EventRefusal(input.EventId, task.EventId, snapshot) is { } eventRefusal)
            return Refuse(eventRefusal, actorUserId, taskId);

        var oldEvent = EventOf(task.EventId, snapshot);
        var newEvent = EventOf(input.EventId, snapshot);
        var (start, startRefusal) = ResolveDate(input.Start, task.StartDayOffset, oldEvent, newEvent);
        var (due, dueRefusal) = ResolveDate(input.Due, task.DueDayOffset, oldEvent, newEvent);
        var dateRefusal = startRefusal ?? dueRefusal ?? OrderRefusal(start, due, newEvent);
        if (dateRefusal is not null)
            return Refuse(dateRefusal, actorUserId, taskId);

        var changes = Changes(task, input, start, due);
        var fromTeam = TeamName(task, snapshot);
        Apply(task, input, start, due, clock.GetCurrentInstant());
        await repository.UpdateAsync(task, ct);

        var moved = changes.Contains("team", StringComparer.Ordinal)
            ? $"; moved from {fromTeam} to {TeamName(task, snapshot)}"
            : string.Empty;
        await audit.LogAsync(TasksAuditActions.TaskUpdated, AuditSubjectType, task.Id,
            $"Task '{task.Title}' on {TeamName(task, snapshot)} updated ({(changes.Count == 0 ? "nothing changed" : string.Join(", ", changes))}){moved}",
            actorUserId, targetId: task.OwnerId, targetType: task.OwnerKind);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> SetStatusAsync(
        Guid taskId, TaskItemStatus status, string? blockedNote, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);
        if (!Enum.IsDefined(status))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        var note = status == TaskItemStatus.Blocked ? blockedNote?.Trim() : null;
        if (status == TaskItemStatus.Blocked)
        {
            if (string.IsNullOrEmpty(note))
                return Refuse("Tasks_Refusal_NoteNeeded", actorUserId, taskId);
            if (note.Length > NoteMaxLength)
                return Refuse("Tasks_Refusal_NoteTooLong", actorUserId, taskId);
        }

        var before = task.Status;
        task.Status = status;
        task.BlockedNote = note;
        task.UpdatedAt = clock.GetCurrentInstant();
        await repository.UpdateAsync(task, ct);

        await audit.LogAsync(TasksAuditActions.TaskStatusChanged, AuditSubjectType, task.Id,
            $"Task '{task.Title}' on {TeamName(task, snapshot)} changed from {before} to {status}{(note is null ? string.Empty : $": {note}")}",
            actorUserId, targetId: task.OwnerId, targetType: task.OwnerKind);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> DeleteAsync(Guid taskId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        if (!await repository.DeleteAsync(taskId, ct))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        await audit.LogAsync(TasksAuditActions.TaskDeleted, AuditSubjectType, task.Id,
            $"Task '{task.Title}' on {TeamName(task, snapshot)} deleted with {task.Assignments.Count} person(s) and {task.Dependencies.Count} link(s)",
            actorUserId, targetId: task.OwnerId, targetType: task.OwnerKind);

        return new();
    }

    public async Task<TaskResult> AssignAsync(Guid taskId, Guid userId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);
        var person = await users.GetUserInfoAsync(userId, ct);
        if (person is null)
            return Refuse("Tasks_Refusal_NoPerson", actorUserId, taskId);
        userId = person.Id;
        if (task.Assignments.Any(a => a.UserId == userId))
            return Refuse("Tasks_Refusal_AlreadyOn", actorUserId, taskId);

        var assignment = new TaskAssignment
        {
            Id = Guid.NewGuid(),
            TaskItemId = task.Id,
            UserId = userId,
            State = TaskAssignmentState.Confirmed,
            CreatedAt = clock.GetCurrentInstant(),
        };
        if (!await repository.AddAssignmentAsync(assignment, ct))
            return Refuse("Tasks_Refusal_AlreadyOn", actorUserId, taskId);
        task.Assignments.Add(assignment);

        await audit.LogAsync(TasksAuditActions.TaskAssigned, AuditSubjectType, task.Id,
            $"Assigned to task '{task.Title}' on {TeamName(task, snapshot)}",
            actorUserId, targetId: userId, targetType: AuditSubjectTypes.User);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> UnassignAsync(Guid taskId, Guid userId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        // A request is answered with approve or decline, so its email is never skipped.
        var existing = task.Assignments.FirstOrDefault(a => a.UserId == userId && a.State == TaskAssignmentState.Confirmed);
        if (existing is null || !await repository.RemoveAssignmentAsync(taskId, userId, ct))
            return Refuse("Tasks_Refusal_NotOn", actorUserId, taskId);
        task.Assignments.Remove(existing);

        await audit.LogAsync(TasksAuditActions.TaskUnassigned, AuditSubjectType, task.Id,
            $"Unassigned from task '{task.Title}' on {TeamName(task, snapshot)}",
            actorUserId, targetId: userId, targetType: AuditSubjectTypes.User);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> AddDependencyAsync(Guid taskId, Guid dependsOnTaskId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task) || !snapshot.Tasks.TryGetValue(dependsOnTaskId, out var other))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);
        if (taskId == dependsOnTaskId)
            return Refuse("Tasks_Refusal_DependsOnSelf", actorUserId, taskId);
        if (task.Dependencies.Any(d => d.DependsOnTaskItemId == dependsOnTaskId))
            return Refuse("Tasks_Refusal_DependencyExists", actorUserId, taskId);
        if (Reaches(snapshot.Tasks, from: dependsOnTaskId, to: taskId))
            return Refuse("Tasks_Refusal_DependencyCycle", actorUserId, taskId);

        var dependency = new TaskDependency { Id = Guid.NewGuid(), TaskItemId = taskId, DependsOnTaskItemId = dependsOnTaskId };
        if (!await repository.AddDependencyAsync(dependency, ct))
            return Refuse("Tasks_Refusal_DependencyExists", actorUserId, taskId);
        task.Dependencies.Add(dependency);

        await audit.LogAsync(TasksAuditActions.TaskDependencyAdded, AuditSubjectType, task.Id,
            $"Task '{task.Title}' now waits on '{other.Title}'",
            actorUserId, targetId: other.Id, targetType: AuditSubjectType);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> RemoveDependencyAsync(Guid taskId, Guid dependsOnTaskId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        var dependency = task.Dependencies.FirstOrDefault(d => d.DependsOnTaskItemId == dependsOnTaskId);
        if (dependency is null || !await repository.RemoveDependencyAsync(taskId, dependsOnTaskId, ct))
            return Refuse("Tasks_Refusal_NoDependency", actorUserId, taskId);
        task.Dependencies.Remove(dependency);

        var otherTitle = snapshot.Tasks.TryGetValue(dependsOnTaskId, out var other) ? other.Title : dependsOnTaskId.ToString();
        await audit.LogAsync(TasksAuditActions.TaskDependencyRemoved, AuditSubjectType, task.Id,
            $"Task '{task.Title}' no longer waits on '{otherTitle}'",
            actorUserId, targetId: dependsOnTaskId, targetType: AuditSubjectType);

        return new(ToInfo(task, snapshot));
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        var held = (await repository.GetAllAsync(ct))
            .SelectMany(t => t.Assignments.Where(a => a.UserId == userId).Select(a => (Task: t, Assignment: a)))
            .OrderBy(x => x.Assignment.CreatedAt)
            .ToList();

        return
        [
            new UserDataSlice(ExportSection, held.Select(x => new
            {
                Task = x.Task.Title,
                State = x.Assignment.State.ToString(),
                Since = x.Assignment.CreatedAt.ToIso8601(),
            }).ToList()),
        ];
    }

    /// <summary>Assignments and requests go. Free text on a task is not tied to a person and stays.</summary>
    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        repository.RemoveUserAssignmentsAsync(userId, ct);

    public async Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct)
    {
        var moved = await repository.ReassignUserAsync(mergedFromUserId, mergedToUserId, ct);
        if (moved == 0)
            return;

        await audit.LogAsync(TasksAuditActions.TaskAssigned, AuditSubjectTypes.User, mergedToUserId,
            $"Took over {moved} task place(s) from merged account {mergedFromUserId}",
            actorUserId, targetId: mergedFromUserId, targetType: AuditSubjectTypes.User);
    }

    private sealed record Snapshot(
        Dictionary<Guid, TaskItem> Tasks,
        IReadOnlyDictionary<Guid, TeamInfo> Teams,
        IReadOnlyDictionary<Guid, EventSettingsInfo> Events);

    private sealed record StoredDate(LocalDate? Fixed, int? DayOffset);

    private async Task<Snapshot> LoadAsync(CancellationToken ct) => new(
        (await repository.GetAllAsync(ct)).ToDictionary(t => t.Id),
        await teams.GetTeamsAsync(ct),
        (await settings.GetAllEventSettingsAsync(ct)).ToDictionary(e => e.Id));

    private async Task<string?> TeamRefusalAsync(Guid teamId, CancellationToken ct)
    {
        var team = await teams.GetTeamAsync(teamId, ct);
        return team is { IsActive: true, IsSystemTeam: false } ? null : "Tasks_Refusal_NoTeam";
    }

    private string? InputRefusal(TaskInput input) => InputRefusals(input).Select(r => r.Key).FirstOrDefault();

    /// <summary>Every rule the input breaks, in the order they are checked. Field names are the bulk payload's.</summary>
    private IEnumerable<(string Field, string Key)> InputRefusals(TaskInput input)
    {
        var title = input.Title?.Trim();
        if (string.IsNullOrEmpty(title))
            yield return ("title", "Tasks_Refusal_NoTitle");
        else if (title.Length > TitleMaxLength)
            yield return ("title", "Tasks_Refusal_TitleTooLong");
        if (input.Description is { Length: > DescriptionMaxLength })
            yield return ("description", "Tasks_Refusal_DescriptionTooLong");
        if (input.SlotCount < 1)
            yield return ("slotCount", "Tasks_Refusal_NoSlots");
        if (input.ApprovalReason is { } reason && input.NeedsApproval && reason.Trim().Length > ReasonMaxLength)
            yield return ("approvalReason", "Tasks_Refusal_ReasonTooLong");
    }

    /// <summary>An event is picked only when new or changed: a task keeps an event that has since been withdrawn.</summary>
    private string? EventRefusal(Guid? eventId, Guid? currentEventId, Snapshot snapshot)
    {
        if (eventId is null || eventId == currentEventId)
            return null;
        return snapshot.Events.TryGetValue(eventId.Value, out var e) && e.Status != EventSettingsStatus.Deleted
            ? null
            : "Tasks_Refusal_NoEvent";
    }

    private static EventSettingsInfo? EventOf(Guid? eventId, Snapshot snapshot) =>
        eventId is { } id && snapshot.Events.TryGetValue(id, out var e) ? e : null;

    private (StoredDate Date, string? Refusal) ResolveDate(
        TaskDateInput? input, int? currentOffset, EventSettingsInfo? oldEvent, EventSettingsInfo? newEvent)
    {
        if (input is null)
            return (new StoredDate(null, null), null);
        if (!input.IsRelative)
            return (new StoredDate(input.Date, null), null);
        if (newEvent is null)
            return (new StoredDate(null, null), "Tasks_Refusal_EventNeededForRelative");

        // The form shows the date as the old event resolves it; posting it back unchanged keeps the day number.
        if (currentOffset is { } offset && oldEvent is not null && oldEvent.GateOpeningDate.PlusDays(offset) == input.Date)
            return (new StoredDate(null, offset), null);

        return (new StoredDate(null, Period.Between(newEvent.GateOpeningDate, input.Date, PeriodUnits.Days).Days), null);
    }

    private string? OrderRefusal(StoredDate start, StoredDate due, EventSettingsInfo? newEvent)
    {
        var from = Resolve(start, newEvent);
        var to = Resolve(due, newEvent);
        return from is { } f && to is { } t && t < f ? "Tasks_Refusal_DueBeforeStart" : null;
    }

    private static LocalDate? Resolve(StoredDate date, EventSettingsInfo? taskEvent) =>
        date.Fixed ?? (date.DayOffset is { } offset && taskEvent is not null ? taskEvent.GateOpeningDate.PlusDays(offset) : null);

    private static void Apply(TaskItem task, TaskInput input, StoredDate start, StoredDate due, Instant now)
    {
        task.OwnerKind = TeamOwner.Kind;
        task.OwnerId = input.TeamId;
        task.Title = input.Title.Trim();
        task.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description;
        task.EventId = input.EventId;
        task.StartDate = start.Fixed;
        task.StartDayOffset = start.DayOffset;
        task.DueDate = due.Fixed;
        task.DueDayOffset = due.DayOffset;
        task.Priority = input.Priority;
        task.SlotCount = input.SlotCount;
        task.NeedsApproval = input.NeedsApproval;
        task.ApprovalReason = ApprovalReasonOf(input);
        task.IsHidden = input.IsHidden;
        task.UpdatedAt = now;
    }

    private static string? ApprovalReasonOf(TaskInput input) =>
        input.NeedsApproval && !string.IsNullOrWhiteSpace(input.ApprovalReason) ? input.ApprovalReason.Trim() : null;

    private static List<string> Changes(TaskItem task, TaskInput input, StoredDate start, StoredDate due)
    {
        var changes = new List<string>();
        void Check(bool changed, string name)
        {
            if (changed)
                changes.Add(name);
        }

        Check(task.OwnerId != input.TeamId, "team");
        Check(!string.Equals(task.Title, input.Title.Trim(), StringComparison.Ordinal), "title");
        Check(!string.Equals(task.Description ?? string.Empty, input.Description ?? string.Empty, StringComparison.Ordinal), "description");
        Check(task.EventId != input.EventId, "event");
        Check(task.StartDate != start.Fixed || task.StartDayOffset != start.DayOffset, "start");
        Check(task.DueDate != due.Fixed || task.DueDayOffset != due.DayOffset, "due");
        Check(task.Priority != input.Priority, "priority");
        Check(task.SlotCount != input.SlotCount, "slots");
        Check(task.NeedsApproval != input.NeedsApproval, "needs approval");
        Check(!string.Equals(task.ApprovalReason, ApprovalReasonOf(input), StringComparison.Ordinal), "approval reason");
        Check(task.IsHidden != input.IsHidden, "hidden");
        return changes;
    }

    private static string TeamName(TaskItem task, Snapshot snapshot) =>
        snapshot.Teams.TryGetValue(task.OwnerId, out var team) ? team.Name : $"{task.OwnerKind} {task.OwnerId}";

    private static bool Reaches(IReadOnlyDictionary<Guid, TaskItem> tasks, Guid from, Guid to)
    {
        var seen = new HashSet<Guid>();
        var stack = new Stack<Guid>([from]);
        while (stack.TryPop(out var id))
        {
            if (id == to)
                return true;
            if (!seen.Add(id) || !tasks.TryGetValue(id, out var task))
                continue;
            foreach (var dependency in task.Dependencies)
                stack.Push(dependency.DependsOnTaskItemId);
        }

        return false;
    }

    private static TaskInfo ToInfo(TaskItem task, Snapshot snapshot)
    {
        var team = snapshot.Teams.GetValueOrDefault(task.OwnerId);
        var taskEvent = EventOf(task.EventId, snapshot);
        return new TaskInfo(
            task.Id,
            new Owner(task.OwnerKind, task.OwnerId),
            team?.Name ?? string.Empty,
            team?.Slug ?? string.Empty,
            team?.IsHidden ?? false,
            task.Title,
            task.Description,
            task.EventId,
            taskEvent?.EventName,
            DateInfo(task.StartDate, task.StartDayOffset, taskEvent),
            DateInfo(task.DueDate, task.DueDayOffset, taskEvent),
            task.Status,
            task.BlockedNote,
            task.Priority,
            task.SlotCount,
            task.NeedsApproval,
            task.ApprovalReason,
            task.IsHidden,
            task.Assignments
                .OrderBy(a => a.CreatedAt)
                .Select(a => new TaskAssignmentInfo(a.UserId, a.State == TaskAssignmentState.Confirmed, a.CreatedAt))
                .ToList(),
            task.Dependencies
                .Select(d => snapshot.Tasks.GetValueOrDefault(d.DependsOnTaskItemId))
                .OfType<TaskItem>()
                .Select(o => new TaskLinkInfo(o.Id, o.Title, o.Status))
                .ToList());
    }

    private static TaskDateInfo? DateInfo(LocalDate? fixedDate, int? offset, EventSettingsInfo? taskEvent) =>
        fixedDate is null && offset is null
            ? null
            : new TaskDateInfo(offset, Resolve(new StoredDate(fixedDate, offset), taskEvent));

    /// <summary>Logs the refusal by its resource key and answers it in the current UI culture.</summary>
    private TaskResult Refuse(string key, Guid actorUserId, Guid? taskId = null)
    {
        logger.LogWarning("Task write refused ({Refusal}) for {ActorUserId} on task {TaskId}", key, actorUserId, taskId);
        return new(Refusal: localizer[key].Value);
    }

    // Claiming and requests, as the actor. A claim never adds team membership.
    public async Task<TaskResult> ClaimAsync(Guid taskId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);
        if (task.Status is TaskItemStatus.Done or TaskItemStatus.Cancelled)
            return Refuse("Tasks_Refusal_Finished", actorUserId, taskId);
        if (task.Assignments.FirstOrDefault(a => a.UserId == actorUserId) is { } held)
            return Refuse(held.State == TaskAssignmentState.Confirmed ? "Tasks_Refusal_YouAreOn" : "Tasks_Refusal_YouRequested", actorUserId, taskId);
        if (task.Assignments.Count(a => a.State == TaskAssignmentState.Confirmed) >= task.SlotCount)
            return Refuse("Tasks_Refusal_Full", actorUserId, taskId);

        // The slot check above is the only guard: two claims at the same moment may both land, which shows as 5 of 4.
        var state = task.NeedsApproval ? TaskAssignmentState.Requested : TaskAssignmentState.Confirmed;
        var assignment = new TaskAssignment
        {
            Id = Guid.NewGuid(),
            TaskItemId = task.Id,
            UserId = actorUserId,
            State = state,
            CreatedAt = clock.GetCurrentInstant(),
        };
        if (!await repository.AddAssignmentAsync(assignment, ct))
            return Refuse("Tasks_Refusal_YouAreOn", actorUserId, taskId);
        task.Assignments.Add(assignment);

        var (action, text) = state == TaskAssignmentState.Confirmed
            ? (TasksAuditActions.TaskClaimed, "Took a place on")
            : (TasksAuditActions.TaskRequested, "Asked to join");
        await audit.LogAsync(action, AuditSubjectType, task.Id,
            $"{text} task '{task.Title}' on {TeamName(task, snapshot)}",
            actorUserId, targetId: actorUserId, targetType: AuditSubjectTypes.User);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> ReleaseAsync(Guid taskId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        var held = task.Assignments.FirstOrDefault(a => a.UserId == actorUserId && a.State == TaskAssignmentState.Confirmed);
        if (held is null || !await repository.RemoveAssignmentAsync(taskId, actorUserId, ct))
            return Refuse("Tasks_Refusal_YouAreNotOn", actorUserId, taskId);
        task.Assignments.Remove(held);

        await audit.LogAsync(TasksAuditActions.TaskReleased, AuditSubjectType, task.Id,
            $"Gave back their place on task '{task.Title}' on {TeamName(task, snapshot)}",
            actorUserId, targetId: actorUserId, targetType: AuditSubjectTypes.User);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> WithdrawRequestAsync(Guid taskId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        var request = RequestOf(task, actorUserId);
        if (request is null || !await repository.RemoveRequestAsync(taskId, actorUserId, ct))
            return Refuse("Tasks_Refusal_NoYourRequest", actorUserId, taskId);
        task.Assignments.Remove(request);

        await audit.LogAsync(TasksAuditActions.TaskRequestWithdrawn, AuditSubjectType, task.Id,
            $"Took back their request to join task '{task.Title}' on {TeamName(task, snapshot)}",
            actorUserId, targetId: actorUserId, targetType: AuditSubjectTypes.User);

        return new(ToInfo(task, snapshot));
    }

    public async Task<TaskResult> ApproveRequestAsync(Guid taskId, Guid userId, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        var request = RequestOf(task, userId);
        if (request is null || !await repository.ConfirmRequestAsync(taskId, userId, ct))
            return Refuse("Tasks_Refusal_NoRequest", actorUserId, taskId);
        request.State = TaskAssignmentState.Confirmed;

        // A task that filled up meanwhile is overfilled, not refused.
        var confirmed = task.Assignments.Count(a => a.State == TaskAssignmentState.Confirmed);
        await audit.LogAsync(TasksAuditActions.TaskRequestApproved, AuditSubjectType, task.Id,
            $"Approved a request to join task '{task.Title}' on {TeamName(task, snapshot)} ({confirmed} of {task.SlotCount})",
            actorUserId, targetId: userId, targetType: AuditSubjectTypes.User);

        await SendAnswerAsync(approved: true, task, snapshot, userId, reason: null, ct);
        return new(ToInfo(task, snapshot));
    }

    /// <summary>The optional reason goes only to the email and the audit entry: it is not stored on the task.</summary>
    public async Task<TaskResult> DeclineRequestAsync(
        Guid taskId, Guid userId, string? reason, Guid actorUserId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ct);
        if (!snapshot.Tasks.TryGetValue(taskId, out var task))
            return Refuse("Tasks_Refusal_NoTask", actorUserId, taskId);

        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (reason is { Length: > ReasonMaxLength })
            return Refuse("Tasks_Refusal_ReasonTooLong", actorUserId, taskId);

        var request = RequestOf(task, userId);
        if (request is null || !await repository.RemoveRequestAsync(taskId, userId, ct))
            return Refuse("Tasks_Refusal_NoRequest", actorUserId, taskId);
        task.Assignments.Remove(request);

        await audit.LogAsync(TasksAuditActions.TaskRequestDeclined, AuditSubjectType, task.Id,
            $"Declined a request to join task '{task.Title}' on {TeamName(task, snapshot)}{(reason is null ? string.Empty : $": {reason}")}",
            actorUserId, targetId: userId, targetType: AuditSubjectTypes.User);

        await SendAnswerAsync(approved: false, task, snapshot, userId, reason, ct);
        return new(ToInfo(task, snapshot));
    }

    private static TaskAssignment? RequestOf(TaskItem task, Guid userId) =>
        task.Assignments.FirstOrDefault(a => a.UserId == userId && a.State == TaskAssignmentState.Requested);

    /// <summary>The answer is already saved and audited: a failed email is logged, never undoes it.</summary>
    private async Task SendAnswerAsync(
        bool approved, TaskItem task, Snapshot snapshot, Guid userId, string? reason, CancellationToken ct)
    {
        try
        {
            var person = await users.GetUserInfoAsync(userId, ct)
                ?? throw new InvalidOperationException($"No user {userId} for a request on task {task.Id}");

            var request = new TaskAnswerEmail(
                person.Id, person.Email!, person.BurnerName, task.Id, task.Title, TeamName(task, snapshot), reason,
                person.PreferredLanguage.IsSupportedCultureCode() ? person.PreferredLanguage : CultureCatalog.DefaultCultureCode);
            await email.SendAsync(approved ? emails.RequestApproved(request) : emails.RequestDeclined(request), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Failed to queue the task request answer email for {UserId} on task {TaskId}", userId, task.Id);
        }
    }

    // Bulk load: the whole payload is planned against the same rules a single create uses, then written in one go.
    /// <summary>A task of the payload that passed every check on its own: ready to write.</summary>
    private sealed record BulkPlan(BulkLoadTask Source, string Key, TaskInput Input, StoredDate Start, StoredDate Due);

    // The form's refusal texts in their neutral (English) form: an agent API answers in one language.
    private static readonly ResourceManager EnglishText = new(typeof(TasksResource));

    // The dates a task form can show.
    private static readonly LocalDate FirstFormDate = new(1, 1, 1);
    private static readonly LocalDate LastFormDate = new(9999, 12, 31);

    private static string English(string resourceKey) =>
        EnglishText.GetString(resourceKey, CultureInfo.InvariantCulture) ?? resourceKey;

    private async Task<BulkLoadResult> BulkLoadAsync(BulkLoadRequest request, Guid actorUserId, CancellationToken ct)
    {
        var snapshot = await LoadAsync(ct);
        var problems = new List<BulkLoadProblem>();
        var plans = new List<BulkPlan?>();

        if (request.Tasks.Count == 0)
            problems.Add(new(null, null, "tasks", "Send at least one task."));

        var firstIndexOfKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < request.Tasks.Count; i++)
        {
            var plan = await PlanAsync(i, request.Tasks[i], snapshot, firstIndexOfKey, problems, ct);
            plans.Add(plan);
        }

        CheckDependencies(request.Tasks, firstIndexOfKey, problems);

        if (problems.Count > 0)
        {
            logger.LogWarning("Bulk task load refused with {Problems} problem(s) for {ActorUserId}", problems.Count, actorUserId);
            return new([.. problems], [], request.DryRun);
        }

        var ready = plans.OfType<BulkPlan>().ToList();
        if (request.DryRun)
            return new([], [.. ready.Select(p => new BulkLoadedTask(p.Key, null))], DryRun: true);

        var now = clock.GetCurrentInstant();
        var created = ready.ToDictionary(
            p => p.Key,
            p =>
            {
                var task = new TaskItem { Id = Guid.NewGuid(), OwnerKind = TeamOwner.Kind, CreatedAt = now };
                Apply(task, p.Input, p.Start, p.Due, now);
                return task;
            },
            StringComparer.Ordinal);
        var links = ready
            .SelectMany(p => DependencyKeys(p.Source).Select(key => new TaskDependency
            {
                Id = Guid.NewGuid(),
                TaskItemId = created[p.Key].Id,
                DependsOnTaskItemId = created[key].Id,
            }))
            .ToList();
        await repository.AddManyAsync([.. created.Values], links, ct);

        foreach (var task in created.Values)
        {
            await audit.LogAsync(TasksAuditActions.TaskCreated, AuditSubjectType, task.Id,
                $"Task '{task.Title}' created on {TeamName(task, snapshot)} by bulk load",
                actorUserId, targetId: task.OwnerId, targetType: task.OwnerKind);
        }

        foreach (var plan in ready)
        {
            foreach (var key in DependencyKeys(plan.Source))
            {
                await audit.LogAsync(TasksAuditActions.TaskDependencyAdded, AuditSubjectType, created[plan.Key].Id,
                    $"Task '{created[plan.Key].Title}' now waits on '{created[key].Title}'",
                    actorUserId, targetId: created[key].Id, targetType: AuditSubjectType);
            }
        }

        return new([], [.. ready.Select(p => new BulkLoadedTask(p.Key, created[p.Key].Id))], DryRun: false);
    }

    /// <summary>Null when anything about the task is wrong; every such thing is added to <paramref name="problems"/>.</summary>
    private async Task<BulkPlan?> PlanAsync(
        int index,
        BulkLoadTask task,
        Snapshot snapshot,
        Dictionary<string, int> firstIndexOfKey,
        List<BulkLoadProblem> problems,
        CancellationToken ct)
    {
        var key = task.Key?.Trim();
        var problemsBefore = problems.Count;

        void Problem(string field, string message) => problems.Add(new(index, key, field, message));

        void Refused(string field, string resourceKey) => Problem(field, English(resourceKey));

        if (string.IsNullOrEmpty(key))
            Problem("key", "Give the task a key, to name it in the payload.");
        else if (firstIndexOfKey.TryGetValue(key, out var first))
            Problem("key", $"The key '{key}' is already used by task {first}.");
        else
            firstIndexOfKey[key] = index;

        if (await TeamRefusalAsync(task.TeamId, ct) is { } teamRefusal)
            Refused("team", teamRefusal);

        var input = new TaskInput(
            task.TeamId, task.Title, task.Description, task.EventId, null, null,
            task.Priority, task.SlotCount, task.NeedsApproval, task.ApprovalReason, task.IsHidden);
        foreach (var (field, resourceKey) in InputRefusals(input))
            Refused(field, resourceKey);

        if (!Enum.IsDefined(task.Priority))
            Problem("priority", "That priority does not exist.");

        var eventRefusal = EventRefusal(task.EventId, currentEventId: null, snapshot);
        if (eventRefusal is not null)
            Refused("eventId", eventRefusal);

        var taskEvent = EventOf(task.EventId, snapshot);
        var start = BulkDate("start", task.Start, task.EventId is not null, taskEvent, Problem, Refused);
        var due = BulkDate("due", task.Due, task.EventId is not null, taskEvent, Problem, Refused);
        if (start is not null && due is not null && OrderRefusal(start, due, taskEvent) is { } orderRefusal)
            Refused("due", orderRefusal);

        return problems.Count == problemsBefore && key is not null && start is not null && due is not null
            ? new BulkPlan(task, key, input, start, due)
            : null;
    }

    /// <summary>Null when the date is wrong, after reporting why. An absent date is stored as none.</summary>
    private StoredDate? BulkDate(
        string field,
        BulkLoadDate? date,
        bool hasEventId,
        EventSettingsInfo? taskEvent,
        Action<string, string> problem,
        Action<string, string> refused)
    {
        if (date is null)
            return new StoredDate(null, null);
        if (new object?[] { date.Fixed, date.Day, date.RelativeDate }.Count(x => x is not null) != 1)
        {
            problem(field, "Give exactly one of fixed, day or relativeDate.");
            return null;
        }

        if (date.Fixed is { } fixedDate)
            return new StoredDate(fixedDate, null);

        if (taskEvent is null)
        {
            // An event id that matches nothing has already been reported; only a task with no event is reported here.
            if (!hasEventId)
                refused(field, "Tasks_Refusal_EventNeededForRelative");
            return null;
        }

        if (date.Day is { } day)
        {
            var gate = taskEvent.GateOpeningDate;
            if (day >= Period.Between(gate, FirstFormDate, PeriodUnits.Days).Days
                && day <= Period.Between(gate, LastFormDate, PeriodUnits.Days).Days)
            {
                return new StoredDate(null, day);
            }

            problem(field, $"Day {day} from the event's gate opening is not a date a task can have.");
            return null;
        }

        var (resolved, refusal) = ResolveDate(new TaskDateInput(IsRelative: true, date.RelativeDate!.Value), null, null, taskEvent);
        if (refusal is not null)
        {
            refused(field, refusal);
            return null;
        }

        return resolved;
    }

    /// <summary>The payload keys a task names as what it waits on, each once.</summary>
    private static IEnumerable<string> DependencyKeys(BulkLoadTask task) =>
        (task.DependsOn ?? []).Select(k => k?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal);

    /// <summary>Unknown keys, a task waiting on itself, and circles.</summary>
    private static void CheckDependencies(
        IReadOnlyList<BulkLoadTask> tasks, Dictionary<string, int> firstIndexOfKey, List<BulkLoadProblem> problems)
    {
        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < tasks.Count; i++)
        {
            var key = tasks[i].Key?.Trim();
            if (string.IsNullOrEmpty(key) || firstIndexOfKey.GetValueOrDefault(key, -1) != i)
                continue;

            var waitsOn = new List<string>();
            foreach (var dependency in DependencyKeys(tasks[i]))
            {
                if (string.Equals(dependency, key, StringComparison.Ordinal))
                    problems.Add(new(i, key, "dependsOn", English("Tasks_Refusal_DependsOnSelf")));
                else if (!firstIndexOfKey.ContainsKey(dependency))
                    problems.Add(new(i, key, "dependsOn", $"'{dependency}' is not a task key in this payload."));
                else
                    waitsOn.Add(dependency);
            }

            edges[key] = waitsOn;
        }

        // Depth-first with an explicit stack: a payload can chain far more tasks than the call stack has frames.
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var finished = new HashSet<string>(StringComparer.Ordinal);
        var path = new List<string>();
        var positionOnPath = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<(string Key, int Next)>();

        void Enter(string key)
        {
            positionOnPath[key] = path.Count;
            path.Add(key);
            stack.Push((key, 0));
        }

        foreach (var root in edges.Keys)
        {
            if (finished.Contains(root))
                continue;

            Enter(root);
            while (stack.TryPop(out var frame))
            {
                var waitsOn = edges[frame.Key];
                if (frame.Next == waitsOn.Count)
                {
                    path.RemoveAt(path.Count - 1);
                    positionOnPath.Remove(frame.Key);
                    finished.Add(frame.Key);
                    continue;
                }

                stack.Push((frame.Key, frame.Next + 1));
                var next = waitsOn[frame.Next];
                if (positionOnPath.TryGetValue(next, out var at))
                {
                    var circle = path.Skip(at).ToList();
                    if (reported.Add(string.Join('\n', circle.Order(StringComparer.Ordinal))))
                    {
                        problems.Add(new(firstIndexOfKey[circle[0]], circle[0], "dependsOn",
                            $"These tasks wait on each other in a circle: {string.Join(" -> ", circle.Append(next))}."));
                    }
                }
                else if (!finished.Contains(next))
                {
                    Enter(next);
                }
            }
        }
    }
}
