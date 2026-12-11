using Humans.Notifications.Contracts;

namespace Humans.Notifications.Services;

internal sealed class NotificationInboxRead(
    INotificationInboxService inbox,
    NotificationMeterProvider meterProvider,
    NotificationsCaller caller) : INotificationInboxRead
{
    public async Task<NotificationInboxSnapshot> GetUnreadInboxAsync(CancellationToken ct = default)
    {
        IReadOnlyList<UnreadNotificationDto> notifications = [];
        if (await caller.GetUserIdAsync(ct) is { } userId)
        {
            var result = await inbox.GetInboxAsync(userId, search: null, filter: "all", tab: "unread", ct);
            notifications = result.NeedsAttention
                .Concat(result.Informational)
                .Select(n => new UnreadNotificationDto(
                    n.CreatedAt, n.Source, n.Title, n.ActionUrl, n.Priority, n.Class, !n.IsRead))
                .ToList();
        }

        var meters = await meterProvider.GetMetersAsync(ct);
        return new NotificationInboxSnapshot(
            notifications,
            meters
                .Select(m => new NotificationMeterDto(m.Title, m.Count, m.ActionUrl) { Priority = m.Priority })
                .ToList());
    }
}
