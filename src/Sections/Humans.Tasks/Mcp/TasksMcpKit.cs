using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Tasks.Authorization;
using Humans.Tasks.Services;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime.Text;

namespace Humans.Tasks.Mcp;

/// <summary>
/// What the Tasks tools share. Each call asks <see cref="TasksAccess"/> and runs the same checks, in the same order,
/// as <c>TasksController</c> before it calls the service. A task the caller cannot see is "no such task"; one they
/// can see but may not change is refused; the service's own refusal is passed on as the tool error.
/// </summary>
internal sealed class TasksMcpKit(
    ITaskService tasks,
    IPermissionService permissions,
    IAuthorizationService authorization,
    ITeamService teams,
    ISettingsService settings,
    IUserService users)
{
    public const string ActiveEvent = "active";
    public const string AnyEvent = "any";
    public const string NoEvent = "none";
    private const char Relative = '~';

    public async Task<TasksAccess> AccessAsync(RequestContext<CallToolRequestParams> context, CancellationToken ct)
    {
        var user = context.User ?? throw new InvalidOperationException("The MCP endpoint let an anonymous call through.");
        return await TasksAccess.ForAsync(user, permissions, authorization, ct)
            ?? throw new InvalidOperationException("The MCP caller has no user id.");
    }

    /// <summary>The task, or "no such task" when it does not exist or the caller cannot see it.</summary>
    public async Task<TaskInfo> SeeAsync(Guid id, TasksAccess access, CancellationToken ct) =>
        await tasks.GetTaskAsync(id, ct) is { } task && access.CanSee(task) ? task : throw Fail("No such task.");

    public static McpException Fail(string text) => new(text);

    public static McpException Refused() => new("You may not do that.");

    /// <summary>The slug, the custom slug or the team id.</summary>
    public async Task<TeamInfo?> FindTeamAsync(string slugOrId, CancellationToken ct) =>
        await teams.GetTeamBySlugAsync(slugOrId, ct)
        ?? (Guid.TryParse(slugOrId, out var id) ? await teams.GetTeamAsync(id, ct) : null);

    /// <summary>"active" is the active event, "none" no event; otherwise an event's id or name. A withdrawn event is found only as <paramref name="current"/>.</summary>
    public async Task<Guid?> EventAsync(string text, Guid? current, CancellationToken ct)
    {
        if (string.Equals(text, NoEvent, StringComparison.OrdinalIgnoreCase)) return null;
        if (string.Equals(text, ActiveEvent, StringComparison.OrdinalIgnoreCase))
            return settings.GetActiveEventSettings()?.Id;

        var found = (await settings.GetAllEventSettingsAsync(ct))
            .Where(e => e.Status != EventSettingsStatus.Deleted || e.Id == current)
            .FirstOrDefault(e => Guid.TryParse(text, out var id)
                ? e.Id == id
                : string.Equals(e.EventName, text, StringComparison.OrdinalIgnoreCase));
        return found?.Id ?? throw Fail("No such event.");
    }

    /// <summary>"yyyy-MM-dd", or "~yyyy-MM-dd" for a date that counts from the event's gate opening; empty clears.</summary>
    public static TaskDateInput? Date(string text)
    {
        if (text.Length == 0) return null;
        var relative = text[0] == Relative;
        var parsed = LocalDatePattern.Iso.Parse(relative ? text[1..] : text);
        return parsed.Success ? new TaskDateInput(relative, parsed.Value) : throw Fail("Dates are yyyy-MM-dd, or ~yyyy-MM-dd from gate opening.");
    }

    /// <summary>Resolves a user id, or a burner name the way the page's person search does. An ambiguous name lists its candidates.</summary>
    public async Task<Guid> PersonAsync(string person, CancellationToken ct)
    {
        if (Guid.TryParse(person, out var id)) return id;

        var matches = await users.SearchUsersAsync(person, PersonSearchFields.Name, 10, ct);
        var exact = matches.Where(m => string.Equals(m.BurnerName, person, StringComparison.OrdinalIgnoreCase)).ToList();
        var pick = exact.Count == 1 ? exact : [.. matches];
        return pick.Count switch
        {
            0 => throw Fail("No such person."),
            1 => pick[0].UserId,
            _ => throw Fail("Which one? " + string.Join(", ", pick.Select(m => $"{m.BurnerName} ({m.UserId})"))),
        };
    }

    public static TaskRow Row(TaskInfo task, TasksAccess access) =>
        new(
            task.Id, task.Title, task.TeamSlug, task.Status.ToString(), task.Priority.ToString(),
            Iso(task.Start), Iso(task.Due), task.SlotCount, task.OpenSlots, task.NeedsApproval, task.IsEffectivelyHidden,
            task.IsWaiting, access.PlaceOn(task)?.ToString());

    /// <summary>The details page: requests show only to managers; a task waited on that the caller cannot see is "hidden task".</summary>
    public async Task<TaskView> ViewAsync(TaskInfo task, TasksAccess access, CancellationToken ct)
    {
        var visible = (await tasks.GetTasksAsync(ct)).Where(access.CanSee).Select(t => t.Id).ToHashSet();
        var shown = task.Assignments.Where(a => a.IsConfirmed || access.Manages(task)).ToList();
        var names = await users.GetUserInfosAsync(shown.Select(a => a.UserId), ct);

        return new TaskView(Row(task, access))
        {
            Description = task.Description,
            BlockedNote = task.BlockedNote,
            Event = task.EventName,
            ApprovalReason = task.ApprovalReason,
            People = [.. shown.Select(a => new TaskPerson(a.UserId, names.GetValueOrDefault(a.UserId)?.BurnerName, a.IsConfirmed))],
            WaitingOn =
            [
                .. task.WaitingOn.Select(l => visible.Contains(l.Id)
                    ? new TaskWait(l.Id, l.Title, l.Status.ToString())
                    : new TaskWait(l.Id, "hidden task", null)),
            ],
        };
    }

    /// <summary>See the task, check <paramref name="allowed"/>, run the write as the caller and answer with the task after it.</summary>
    public async Task<TaskView> ChangeAsync(
        RequestContext<CallToolRequestParams> context, Guid id, Func<TaskInfo, TasksAccess, bool> allowed,
        Func<TasksAccess, Task<TaskResult>> change, CancellationToken ct)
    {
        var access = await AccessAsync(context, ct);
        var task = await SeeAsync(id, access, ct);
        if (!allowed(task, access)) throw Refused();
        return await AnswerAsync(await change(access), access, ct);
    }

    public async Task<TaskView> AnswerAsync(TaskResult result, TasksAccess access, CancellationToken ct) =>
        result.Succeeded ? await ViewAsync(result.Task!, access, ct) : throw Fail(result.Refusal!);

    private static string? Iso(TaskDateInfo? date) => date?.Resolved is { } d ? (date.IsRelative ? "~" : "") + LocalDatePattern.Iso.Format(d) : null;
}

/// <summary>One line of a list. Team is its slug; status, priority and place are names; dates are <c>yyyy-MM-dd</c>, <c>~</c> first when relative. Place is Confirmed, Requested or CanClaim.</summary>
[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal record TaskRow(
    Guid Id, string Title, string Team, string Status, string Priority, string? Start, string? Due,
    int Slots, int OpenSlots, bool NeedsApproval, bool Hidden, bool Waiting, string? Place);

/// <summary>A task as its page shows it, flat so it renders as lines. A date that counts from the event's gate opening starts with "~".</summary>
[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TaskView : TaskRow
{
    public TaskView(TaskRow row) : base(row)
    {
    }

    public string? Description { get; init; }
    public string? BlockedNote { get; init; }
    public string? Event { get; init; }
    public string? ApprovalReason { get; init; }
    public IReadOnlyList<TaskPerson> People { get; init; } = [];
    public IReadOnlyList<TaskWait> WaitingOn { get; init; } = [];
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TaskPerson(Guid UserId, string? Name, bool Confirmed);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TaskWait(Guid Id, string Title, string? Status);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TaskRemoved(Guid Id, string Title);
