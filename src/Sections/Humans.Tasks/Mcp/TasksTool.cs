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
    [Description("Tasks you can see, most needed first; with id, that one task in full. Filters: the active event's and undated, unfinished.")]
    public async Task<object> TasksAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("One task, in full; no filters.")]
        Guid? id = null,
        [Description("Team slug or id.")] string? team = null,
        [Description("Only this status.")] TaskItemStatus? status = null,
        [Description("Event name or id; 'any' for all. Default: active.")]
        string? @event = null,
        [Description("Include done and cancelled.")]
        bool includeFinished = false,
        [Description("Only with a free slot.")]
        bool openSlotsOnly = false,
        [Description("Only ones you are on or asked to join.")]
        bool mine = false,
        [Description("Rows, 1 to 200. Default 50.")]
        int limit = 50,
        CancellationToken ct = default)
    {
        var access = await kit.AccessAsync(context, ct);
        if (id is { } one)
            return await kit.ViewAsync(await kit.SeeAsync(one, access, ct), access, ct);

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
        return TaskRowOrder.Order(shown).Take(Math.Clamp(limit, 1, MaxItems)).Select(t => TasksMcpKit.Row(t, access)).ToList();
    }

    private async Task<string> EventChoiceAsync(string? text, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(text) || string.Equals(text, TasksMcpKit.ActiveEvent, StringComparison.OrdinalIgnoreCase)
            ? TaskListFilter.ActiveEvent
            : string.Equals(text, TasksMcpKit.AnyEvent, StringComparison.OrdinalIgnoreCase)
                ? TaskListFilter.AnyEvent
                : (await kit.EventAsync(text, null, ct))?.ToString() ?? throw TasksMcpKit.Fail("No such event.");
}
