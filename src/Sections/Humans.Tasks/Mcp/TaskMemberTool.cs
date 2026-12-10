using System.ComponentModel;
using System.Text.Json.Serialization;
using Humans.Tasks.Domain;
using Humans.Tasks.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Tasks.Mcp;

/// <summary>What <c>task_mine</c> does.</summary>
internal enum TaskMineAction
{
    [JsonStringEnumMemberName("claim")] Claim,
    [JsonStringEnumMemberName("release")] Release,
    [JsonStringEnumMemberName("withdraw")] Withdraw,
    [JsonStringEnumMemberName("status")] Status,
}

/// <summary>What any member may do on a task they can see: take a place, give it back, take back a request, set a status they may.</summary>
[McpServerToolType]
[Authorize]
internal sealed class TaskMemberTool(TasksMcpKit kit, ITaskService tasks)
{
    [McpServerTool(Name = "task_mine", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Your place on a task: claim a free slot (or ask, if it needs approval), release it, withdraw a request, or set the status (people on it any but Cancelled; Blocked needs a note).")]
    public Task<TaskView> MineAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("What to do.")] TaskMineAction action,
        [Description("Task id.")] Guid id,
        [Description("New status (status).")] TaskItemStatus? status = null,
        [Description("Why blocked (status).")] string? note = null,
        CancellationToken ct = default) =>
        action switch
        {
            TaskMineAction.Claim => kit.ChangeAsync(context, id, (_, _) => true, a => tasks.ClaimAsync(id, a.UserId, ct), ct),
            TaskMineAction.Release => kit.ChangeAsync(context, id, (_, _) => true, a => tasks.ReleaseAsync(id, a.UserId, ct), ct),
            TaskMineAction.Withdraw => kit.ChangeAsync(context, id, (_, _) => true, a => tasks.WithdrawRequestAsync(id, a.UserId, ct), ct),
            TaskMineAction.Status when status is { } set => kit.ChangeAsync(
                context, id, (task, access) => access.CanSetStatus(task, set),
                a => tasks.SetStatusAsync(id, set, note, a.UserId, ct), ct),
            TaskMineAction.Status => throw TasksMcpKit.Fail("Missing: status."),
            _ => throw TasksMcpKit.Fail("Unknown action."),
        };
}
