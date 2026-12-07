using System.ComponentModel;
using Humans.Tasks.Authorization;
using Humans.Tasks.Models;
using Humans.Tasks.Services;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Tasks.Mcp;

/// <summary>
/// What a task manager does on the pages: add, edit, delete, assign, set what a task waits on, answer requests. Seen
/// only by people holding <c>Tasks.Manage</c> on some team; each call still checks the team it acts on.
/// </summary>
[McpServerToolType]
[Authorize(Policy = TasksManagerPolicy.Name)]
internal sealed class TaskManagerTool(TasksMcpKit kit, ITaskService tasks)
{
    private const string TaskId = "The task id.";
    private const string UserId = "The person's user id, as `task` lists it.";

    [McpServerTool(Name = "task_add", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a task to a team you manage. Dates are yyyy-MM-dd; relative ones count from the event's gate opening.")]
    public async Task<TaskView> AddAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Team slug or id.")] string team,
        [Description("Title, up to 200 characters.")] string title,
        [Description("Markdown.")] string? description = null,
        [Description("Event name or id, or 'none'. Default: the active event.")] string? @event = null,
        [Description("Start date.")] string? start = null,
        [Description("Start counts from gate opening.")] bool startRelative = false,
        [Description("Due date.")] string? due = null,
        [Description("Due counts from gate opening.")] bool dueRelative = false,
        [Description("Default Important.")] SlotPriority priority = SlotPriority.Important,
        [Description("People needed. Default 1.")] int slots = 1,
        [Description("Joining needs a manager's approval.")] bool needsApproval = false,
        [Description("Shown to people asking to join.")] string? approvalReason = null,
        [Description("Only managers and people on it see it.")] bool hidden = false,
        CancellationToken ct = default)
    {
        var access = await kit.AccessAsync(context, ct);
        var found = await kit.FindTeamAsync(team, ct) ?? throw TasksMcpKit.Fail("No such team.");
        if (!access.Manages(found.Id)) throw TasksMcpKit.Refused();

        var input = new TaskInput(
            found.Id, title, description,
            await kit.EventAsync(string.IsNullOrWhiteSpace(@event) ? TasksMcpKit.ActiveEvent : @event, null, ct),
            TasksMcpKit.Date(start ?? "", startRelative), TasksMcpKit.Date(due ?? "", dueRelative),
            priority, slots, needsApproval, approvalReason, hidden);
        return await kit.AnswerAsync(await tasks.CreateAsync(input, access.UserId, ct), access, ct);
    }

    [McpServerTool(Name = "task_edit", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a task. Only what you give changes; empty text clears a text, date or approval reason, 'none' clears the event.")]
    public async Task<TaskView> EditAsync(
        RequestContext<CallToolRequestParams> context,
        [Description(TaskId)] Guid id,
        [Description("Move to this team (slug or id); you need to manage both.")] string? team = null,
        [Description("Title, up to 200 characters.")] string? title = null,
        [Description("Markdown.")] string? description = null,
        [Description("Event name or id, or 'none'.")] string? @event = null,
        [Description("Start date, yyyy-MM-dd.")] string? start = null,
        [Description("Start counts from gate opening.")] bool? startRelative = null,
        [Description("Due date, yyyy-MM-dd.")] string? due = null,
        [Description("Due counts from gate opening.")] bool? dueRelative = null,
        [Description("Priority.")] SlotPriority? priority = null,
        [Description("People needed.")] int? slots = null,
        [Description("Joining needs a manager's approval.")] bool? needsApproval = null,
        [Description("Shown to people asking to join.")] string? approvalReason = null,
        [Description("Only managers and people on it see it.")] bool? hidden = null,
        CancellationToken ct = default)
    {
        var access = await kit.AccessAsync(context, ct);
        var task = await kit.SeeAsync(id, access, ct);
        if (!access.Manages(task)) throw TasksMcpKit.Refused();

        var input = TaskForm.From(task).ToInput();
        if (team is not null)
        {
            var found = await kit.FindTeamAsync(team, ct) ?? throw TasksMcpKit.Fail("No such team.");
            if (found.Id != task.Owner.Id && !access.CanMove(task, found.Id)) throw TasksMcpKit.Refused();
            input = input with { TeamId = found.Id };
        }

        input = input with
        {
            Title = title ?? input.Title,
            Description = Given(description, input.Description),
            EventId = @event is null ? input.EventId : await kit.EventAsync(@event, task.EventId, ct),
            Start = Moved(start, startRelative, input.Start),
            Due = Moved(due, dueRelative, input.Due),
            Priority = priority ?? input.Priority,
            SlotCount = slots ?? input.SlotCount,
            NeedsApproval = needsApproval ?? input.NeedsApproval,
            ApprovalReason = Given(approvalReason, input.ApprovalReason),
            IsHidden = hidden ?? input.IsHidden,
        };
        return await kit.AnswerAsync(await tasks.UpdateAsync(id, input, access.UserId, ct), access, ct);
    }

    [McpServerTool(Name = "task_delete", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a task for good.")]
    public async Task<TaskRemoved> DeleteAsync(
        RequestContext<CallToolRequestParams> context, [Description(TaskId)] Guid id, CancellationToken ct = default)
    {
        var access = await kit.AccessAsync(context, ct);
        var task = await kit.SeeAsync(id, access, ct);
        if (!access.Manages(task)) throw TasksMcpKit.Refused();

        var result = await tasks.DeleteAsync(id, access.UserId, ct);
        return result.Succeeded ? new TaskRemoved(id, task.Title) : throw TasksMcpKit.Fail(result.Refusal!);
    }

    [McpServerTool(Name = "task_assign", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Put a person on a task, even past its slots.")]
    public Task<TaskView> AssignAsync(
        RequestContext<CallToolRequestParams> context,
        [Description(TaskId)] Guid id,
        [Description("User id, or the exact burner name.")] string person,
        CancellationToken ct = default) =>
        kit.ChangeAsync(
            context, id, (task, access) => access.Manages(task),
            async a => await tasks.AssignAsync(id, await kit.PersonAsync(person, ct), a.UserId, ct), ct);

    [McpServerTool(Name = "task_unassign", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Take a person off a task.")]
    public Task<TaskView> UnassignAsync(
        RequestContext<CallToolRequestParams> context,
        [Description(TaskId)] Guid id,
        [Description(UserId)] Guid userId,
        CancellationToken ct = default) =>
        kit.ChangeAsync(context, id, (task, access) => access.Manages(task), a => tasks.UnassignAsync(id, userId, a.UserId, ct), ct);

    [McpServerTool(Name = "task_wait_add", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Make a task wait on another one you can see.")]
    public Task<TaskView> AddWaitAsync(
        RequestContext<CallToolRequestParams> context,
        [Description(TaskId)] Guid id,
        [Description("The task it waits on.")] Guid dependsOn,
        CancellationToken ct = default) =>
        kit.ChangeAsync(
            context, id, (task, access) => access.Manages(task),
            async a => await tasks.GetTaskAsync(dependsOn, ct) is { } other && a.CanSee(other)
                ? await tasks.AddDependencyAsync(id, dependsOn, a.UserId, ct)
                : new TaskResult(Refusal: "No such task."), ct);

    [McpServerTool(Name = "task_wait_remove", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Stop a task waiting on another.")]
    public Task<TaskView> RemoveWaitAsync(
        RequestContext<CallToolRequestParams> context,
        [Description(TaskId)] Guid id,
        [Description("The task it waits on.")] Guid dependsOn,
        CancellationToken ct = default) =>
        kit.ChangeAsync(context, id, (task, access) => access.Manages(task), a => tasks.RemoveDependencyAsync(id, dependsOn, a.UserId, ct), ct);

    [McpServerTool(Name = "task_approve", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Approve a person's request to join a task. They are emailed.")]
    public Task<TaskView> ApproveAsync(
        RequestContext<CallToolRequestParams> context,
        [Description(TaskId)] Guid id,
        [Description(UserId)] Guid userId,
        CancellationToken ct = default) =>
        kit.ChangeAsync(context, id, (task, access) => access.Manages(task), a => tasks.ApproveRequestAsync(id, userId, a.UserId, ct), ct);

    [McpServerTool(Name = "task_decline", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Decline a person's request to join a task. They are emailed and may ask again.")]
    public Task<TaskView> DeclineAsync(
        RequestContext<CallToolRequestParams> context,
        [Description(TaskId)] Guid id,
        [Description(UserId)] Guid userId,
        [Description("Up to 200 characters, sent to them.")] string? reason = null,
        CancellationToken ct = default) =>
        kit.ChangeAsync(context, id, (task, access) => access.Manages(task), a => tasks.DeclineRequestAsync(id, userId, reason, a.UserId, ct), ct);

    /// <summary>Not given keeps the current text; empty text clears it.</summary>
    private static string? Given(string? given, string? current) =>
        given is null ? current : given.Length == 0 ? null : given;

    /// <summary>A new date, with its own flag or else the current one; only a flag re-reads the current date; neither keeps it.</summary>
    private static TaskDateInput? Moved(string? date, bool? relative, TaskDateInput? current) =>
        date is not null ? TasksMcpKit.Date(date, relative ?? current?.IsRelative ?? false)
        : relative is { } flag && current is not null ? current with { IsRelative = flag }
        : current;
}
