using System.ComponentModel;
using Humans.Base.Extensions;
using Humans.Calendar.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;

namespace Humans.Calendar.Mcp;

/// <summary>
/// The caller's own feed, the same items their calendar subscription gets. A repeating item is returned once with its
/// rule and the time zone it repeats in, since it may have started long before the window. Times are ISO text: the
/// MCP library's serializer does not know NodaTime.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class MyCalendarTool(IICalFeedService feed, IClock clock)
{
    private const int MaxDays = 90;

    [McpServerTool(Name = "my_calendar", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Your own calendar: shifts and other commitments, from now on. Repeating items come once with their rule.")]
    public async Task<IReadOnlyList<CalendarItem>> ListAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Days ahead, 1 to 90. Default 14.")]
        int days = 14,
        CancellationToken ct = default)
    {
        var userId = context.User?.GetUserId() ?? throw new InvalidOperationException("The signed-in caller has no user id.");
        var now = clock.GetCurrentInstant();
        var until = now + Duration.FromDays(Math.Clamp(days, 1, MaxDays));

        return
        [
            .. (await feed.GetFeedItemsAsync(userId, ct))
            .Where(i => i.RecurrenceRule is not null || (i.End >= now && i.Start <= until))
            .OrderBy(i => i.Start)
            .Select(i => new CalendarItem(
                i.Summary, i.Source, i.Start.ToIso8601(), i.End.ToIso8601(), i.Location, i.Url, i.RecurrenceRule,
                i.RecurrenceTimezone))
        ];
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CalendarItem(
    string Title, string Source, string Start, string End, string? Location, string? Link, string? Repeats, string? Zone);
