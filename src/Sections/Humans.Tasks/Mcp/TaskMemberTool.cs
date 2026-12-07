using System.ComponentModel;
using Humans.Tasks.Domain;
using Humans.Tasks.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Tasks.Mcp;

/// <summary>What any member may do on a task they can see: take a place, give it back, take back a request, set a status they may.</summary>
[McpServerToolType]
[Authorize]
internal sealed class TaskMemberTool(TasksMcpKit kit, ITaskService tasks)
{
    [McpServerTool(Name = "task_claim", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Take a free slot on a task, or ask to when it needs approval.")]
    public Task<TaskView> ClaimAsync(
        RequestContext<CallToolRequestParams> context, [Description("The task id.")] Guid id, CancellationToken ct = default) =>
        kit.ChangeAsync(context, id, (_, _) => true, a => tasks.ClaimAsync(id, a.UserId, ct), ct);

    [McpServerTool(Name = "task_release", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Give back your own place on a task.")]
    public Task<TaskView> ReleaseAsync(
        RequestContext<CallToolRequestParams> context, [Description("The task id.")] Guid id, CancellationToken ct = default) =>
        kit.ChangeAsync(context, id, (_, _) => true, a => tasks.ReleaseAsync(id, a.UserId, ct), ct);

    [McpServerTool(Name = "task_withdraw", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Take back your own request to join a task.")]
    public Task<TaskView> WithdrawAsync(
        RequestContext<CallToolRequestParams> context, [Description("The task id.")] Guid id, CancellationToken ct = default) =>
        kit.ChangeAsync(context, id, (_, _) => true, a => tasks.WithdrawRequestAsync(id, a.UserId, ct), ct);

    [McpServerTool(Name = "task_status", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set a task's status. Managers set any; people on it any but Cancelled. Blocked needs a note.")]
    public Task<TaskView> SetStatusAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("The task id.")] Guid id,
        [Description("The new status.")] TaskItemStatus status,
        [Description("Why it is blocked.")] string? blockedNote = null,
        CancellationToken ct = default) =>
        kit.ChangeAsync(
            context, id, (task, access) => access.CanSetStatus(task, status),
            a => tasks.SetStatusAsync(id, status, blockedNote, a.UserId, ct), ct);
}
