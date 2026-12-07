using System.ComponentModel;
using Humans.Tasks.Domain;
using Humans.Tasks.Models;
using Humans.Tasks.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Tasks.Mcp;

/// <summary>
/// The Tasks pages' reads, for every member: the same tasks the browser shows them, hidden ones only to the people
/// who see them there. Burner names only, no emails.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class TasksTool(TasksMcpKit kit, ITaskService tasks)
{
    private const int MaxItems = 200;

    [McpServerTool(Name = "tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Tasks you can see, most needed first. Default: the active event's and undated ones, unfinished.")]
    public async Task<IReadOnlyList<TaskRow>> ListAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Team slug or id.")] string? team = null,
        [Description("Only this status.")] TaskItemStatus? status = null,
        [Description("Event name or id; 'any' for all events. Default: the active event.")] string? @event = null,
        [Description("Include done and cancelled.")] bool includeFinished = false,
        [Description("Only tasks with a free slot.")] bool openSlotsOnly = false,
        [Description("Only tasks you are on or asked to join.")] bool mine = false,
        [Description("Rows to return, 1 to 200. Default 50.")] int limit = 50,
        CancellationToken ct = default)
    {
        var access = await kit.AccessAsync(context, ct);
        var all = await tasks.GetTasksAsync(ct);
        var filter = new TaskListFilter { Status = status, Finished = includeFinished, Event = await EventChoiceAsync(@event, ct) };

        if (team is not null)
        {
            var found = await kit.FindTeamAsync(team, ct);
            if (found is null || !access.CanSeeTeam(found.Id, found.IsHidden, all.Where(t => t.Owner.Id == found.Id)))
                throw TasksMcpKit.Fail("No such team.");
            filter.Team = found.Id;
        }

        var shown = tasks.Listed(all, filter.ToScope())
            .Where(t => access.CanSee(t) && filter.Matches(t)
                && (!openSlotsOnly || (!t.IsFinished && t.OpenSlots > 0))
                && (!mine || t.Assignments.Any(a => a.UserId == access.UserId)));
        return [.. TaskRowOrder.Order(shown).Take(Math.Clamp(limit, 1, MaxItems)).Select(t => TasksMcpKit.Row(t, access))];
    }

    [McpServerTool(Name = "task", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One task as its page shows it: details, who is on it, what it waits on. Missing if it is not yours to see.")]
    public async Task<TaskView> GetAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("The task id.")] Guid id,
        CancellationToken ct = default)
    {
        var access = await kit.AccessAsync(context, ct);
        return await kit.ViewAsync(await kit.SeeAsync(id, access, ct), access, ct);
    }

    private async Task<string> EventChoiceAsync(string? text, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(text) || string.Equals(text, TasksMcpKit.ActiveEvent, StringComparison.OrdinalIgnoreCase)
            ? TaskListFilter.ActiveEvent
            : string.Equals(text, TasksMcpKit.AnyEvent, StringComparison.OrdinalIgnoreCase)
                ? TaskListFilter.AnyEvent
                : (await kit.EventAsync(text, null, ct))?.ToString() ?? throw TasksMcpKit.Fail("No such event.");
}
