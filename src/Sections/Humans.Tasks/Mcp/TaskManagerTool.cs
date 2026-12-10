using System.ComponentModel;
using System.Text.Json.Serialization;
using Humans.Tasks.Authorization;
using Humans.Tasks.Models;
using Humans.Tasks.Services;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Tasks.Mcp;

/// <summary>What <c>task_manage</c> does.</summary>
internal enum TaskManageAction
{
    [JsonStringEnumMemberName("add")] Add,
    [JsonStringEnumMemberName("edit")] Edit,
    [JsonStringEnumMemberName("delete")] Delete,
    [JsonStringEnumMemberName("assign")] Assign,
    [JsonStringEnumMemberName("unassign")] Unassign,
    [JsonStringEnumMemberName("wait_add")] WaitAdd,

    [JsonStringEnumMemberName("wait_remove")]
    WaitRemove,
    [JsonStringEnumMemberName("approve")] Approve,
    [JsonStringEnumMemberName("decline")] Decline,
}

/// <summary>
/// What a task manager does on the pages: add, edit, delete, assign, set what a task waits on, answer requests. Seen
/// only by people holding <c>Tasks.Manage</c> on some team; each call still checks the team it acts on.
/// </summary>
[McpServerToolType]
[Authorize(Policy = TasksManagerPolicy.Name)]
internal sealed class TaskManagerTool(TasksMcpKit kit, ITaskService tasks)
{
    [McpServerTool(Name = "task_manage", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Manage tasks. team..hidden: add/edit; empty clears, omitted keeps.")]
    public async Task<object> ManageAsync(
        RequestContext<CallToolRequestParams> context,
        TaskManageAction action,
        [Description("Not for add.")] Guid? id = null,
        [Description("User id or burner name.")]
        string? person = null,
        Guid? waitOn = null,
        [Description("Slug or id.")] string? team = null,
        string? title = null,
        string? description = null,
        [Description("Name, id or none.")] string? @event = null,
        [Description("yyyy-MM-dd; ~ first counts from gate opening.")]
        string? start = null,
        string? due = null,
        SlotPriority? priority = null,
        int? slots = null,
        bool? needsApproval = null,
        [Description("Approval or decline reason.")]
        string? reason = null,
        bool? hidden = null,
        CancellationToken ct = default)
    {
        switch (action)
        {
            case TaskManageAction.Add:
                Need((nameof(team), Given(team)), (nameof(title), Given(title)));
                return await AddAsync(
                    context, team!, title!, description, @event, start, due, priority, slots,
                    needsApproval, reason, hidden, ct);
            case TaskManageAction.Edit:
                Need((nameof(id), id is not null));
                return await EditAsync(
                    context, id!.Value, team, title, description, @event, start, due, priority,
                    slots, needsApproval, reason, hidden, ct);
            case TaskManageAction.Delete:
                Need((nameof(id), id is not null));
                return await DeleteAsync(context, id!.Value, ct);
            case TaskManageAction.Assign:
                Need((nameof(id), id is not null), (nameof(person), Given(person)));
                return await kit.ChangeAsync(
                    context, id!.Value, (task, access) => access.Manages(task),
                    async a => await tasks.AssignAsync(id.Value, await kit.PersonAsync(person!, ct), a.UserId, ct), ct);
            case TaskManageAction.Unassign:
                Need((nameof(id), id is not null), (nameof(person), Given(person)));
                return await kit.ChangeAsync(
                    context, id!.Value, (task, access) => access.Manages(task),
                    async a => await tasks.UnassignAsync(id.Value, await kit.PersonAsync(person!, ct), a.UserId, ct), ct);
            case TaskManageAction.WaitAdd:
                Need((nameof(id), id is not null), (nameof(waitOn), waitOn is not null));
                return await kit.ChangeAsync(
                    context, id!.Value, (task, access) => access.Manages(task),
                    async a => await tasks.GetTaskAsync(waitOn!.Value, ct) is { } other && a.CanSee(other)
                        ? await tasks.AddDependencyAsync(id.Value, waitOn.Value, a.UserId, ct)
                        : new TaskResult(Refusal: "No such task."), ct);
            case TaskManageAction.WaitRemove:
                Need((nameof(id), id is not null), (nameof(waitOn), waitOn is not null));
                return await kit.ChangeAsync(
                    context, id!.Value, (task, access) => access.Manages(task),
                    a => tasks.RemoveDependencyAsync(id.Value, waitOn!.Value, a.UserId, ct), ct);
            case TaskManageAction.Approve:
                Need((nameof(id), id is not null), (nameof(person), Given(person)));
                return await kit.ChangeAsync(
                    context, id!.Value, (task, access) => access.Manages(task),
                    async a => await tasks.ApproveRequestAsync(id.Value, await kit.PersonAsync(person!, ct), a.UserId, ct), ct);
            case TaskManageAction.Decline:
                Need((nameof(id), id is not null), (nameof(person), Given(person)));
                return await kit.ChangeAsync(
                    context, id!.Value, (task, access) => access.Manages(task),
                    async a => await tasks.DeclineRequestAsync(id.Value, await kit.PersonAsync(person!, ct), reason, a.UserId, ct), ct);
            default:
                throw TasksMcpKit.Fail("Unknown action.");
        }
    }

    private async Task<TaskView> AddAsync(
        RequestContext<CallToolRequestParams> context, string team, string title, string? description, string? @event,
        string? start, string? due, SlotPriority? priority, int? slots,
        bool? needsApproval, string? reason, bool? hidden, CancellationToken ct)
    {
        var access = await kit.AccessAsync(context, ct);
        var found = await kit.FindTeamAsync(team, ct) ?? throw TasksMcpKit.Fail("No such team.");
        if (!access.Manages(found.Id)) throw TasksMcpKit.Refused();

        var input = new TaskInput(
            found.Id, title, description,
            await kit.EventAsync(string.IsNullOrWhiteSpace(@event) ? TasksMcpKit.ActiveEvent : @event, null, ct),
            TasksMcpKit.Date(start ?? ""), TasksMcpKit.Date(due ?? ""),
            priority ?? SlotPriority.Important, slots ?? 1, needsApproval ?? false, reason, hidden ?? false);
        return await kit.AnswerAsync(await tasks.CreateAsync(input, access.UserId, ct), access, ct);
    }

    private async Task<TaskView> EditAsync(
        RequestContext<CallToolRequestParams> context, Guid id, string? team, string? title, string? description,
        string? @event, string? start, string? due, SlotPriority? priority,
        int? slots, bool? needsApproval, string? reason, bool? hidden, CancellationToken ct)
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
            Description = Kept(description, input.Description),
            EventId = @event is null ? input.EventId : await kit.EventAsync(@event, task.EventId, ct),
            Start = start is null ? input.Start : TasksMcpKit.Date(start),
            Due = due is null ? input.Due : TasksMcpKit.Date(due),
            Priority = priority ?? input.Priority,
            SlotCount = slots ?? input.SlotCount,
            NeedsApproval = needsApproval ?? input.NeedsApproval,
            ApprovalReason = Kept(reason, input.ApprovalReason),
            IsHidden = hidden ?? input.IsHidden,
        };
        return await kit.AnswerAsync(await tasks.UpdateAsync(id, input, access.UserId, ct), access, ct);
    }

    private async Task<TaskRemoved> DeleteAsync(RequestContext<CallToolRequestParams> context, Guid id, CancellationToken ct)
    {
        var access = await kit.AccessAsync(context, ct);
        var task = await kit.SeeAsync(id, access, ct);
        if (!access.Manages(task)) throw TasksMcpKit.Refused();

        var result = await tasks.DeleteAsync(id, access.UserId, ct);
        return result.Succeeded ? new TaskRemoved(id, task.Title) : throw TasksMcpKit.Fail(result.Refusal!);
    }

    /// <summary>One line naming every argument the action needs and lacks.</summary>
    private static void Need(params (string Name, bool Given)[] needs)
    {
        var missing = needs.Where(n => !n.Given).Select(n => n.Name).ToList();
        if (missing.Count > 0) throw TasksMcpKit.Fail("Missing: " + string.Join(", ", missing) + ".");
    }

    private static bool Given(string? text) => !string.IsNullOrWhiteSpace(text);

    /// <summary>Not given keeps the current text; empty text clears it.</summary>
    private static string? Kept(string? given, string? current) => given is null ? current : given.Length == 0 ? null : given;
}
