using Humans.Notifications.Contracts;

namespace Humans.Notifications.Services;

internal sealed class NotificationInboxRead(INotificationInboxService inbox) : INotificationInboxRead
{
    public async Task<NotificationInboxSnapshot> GetUnreadInboxAsync(CancellationToken ct = default)
    {
        var result = await inbox.GetInboxAsync(ct);
        return new NotificationInboxSnapshot(
            result.Unread.Select(n => new UnreadNotificationDto(
                n.CreatedAt, n.Source, n.Title, n.ActionUrl, n.Priority, n.Class, true)).ToList(),
            result.Meters.Select(m => new NotificationMeterDto(m.Title, m.Count, m.ActionUrl)
            { Priority = m.Priority }).ToList())
        { Incomplete = result.Incomplete };
    }
}
