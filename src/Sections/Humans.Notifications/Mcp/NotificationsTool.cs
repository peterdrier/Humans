using System.ComponentModel;
using Humans.Base.Extensions;
using Humans.Notifications.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;

namespace Humans.Notifications.Mcp;

/// <summary>The caller's own unread inbox, as the bell shows it. Nothing is marked read.</summary>
[McpServerToolType]
[Authorize]
internal sealed class NotificationsTool(INotificationInboxRead inbox)
{
    private const int MaxItems = 100;

    [McpServerTool(Name = "notifications", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Your unread notifications: a count per source, the newest items, and your to-do counters (left out when a source is given). Marks nothing read.")]
    public async Task<NotificationsResult> ListAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Only this source.")] string? source = null,
        [Description("Newest items to include, 0 to 100. Default 20.")] int limit = 20,
        CancellationToken ct = default)
    {
        var user = context.User ?? throw new InvalidOperationException("The MCP endpoint let an anonymous call through.");
        var snapshot = await inbox.GetUnreadInboxAsync(user, ct);
        var rows = snapshot.Notifications
            .Where(n => source is null || string.Equals(n.Source, source, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return new NotificationsResult(
            rows.Count,
            [.. rows.GroupBy(n => n.Source, StringComparer.Ordinal)
                .Select(g => new SourceCount(g.Key, g.Count()))
                .OrderByDescending(s => s.Count)],
            [.. rows.OrderByDescending(n => n.CreatedAt)
                .Take(Math.Clamp(limit, 0, MaxItems))
                .Select(n => new Item(Instant.FromDateTimeUtc(n.CreatedAt).ToIso8601(), n.Source, n.Title, n.Body, n.ActionUrl, n.Priority.ToString()))],
            source is not null ? null : [.. snapshot.Meters.OrderByDescending(m => m.Priority).Select(m => new Counter(m.Title, m.Count, m.ActionUrl))]);
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record NotificationsResult(
    int Unread, IReadOnlyList<SourceCount> Sources, IReadOnlyList<Item> Items, IReadOnlyList<Counter>? Counters);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record SourceCount(string Source, int Count);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record Item(string Date, string Source, string Title, string? Body, string? Link, string Priority);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record Counter(string Label, int Count, string Link);
