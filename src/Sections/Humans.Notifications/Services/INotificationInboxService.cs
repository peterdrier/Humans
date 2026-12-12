using Humans.Base.Interfaces;
using Humans.Notifications.Contracts;
using NodaTime;

namespace Humans.Notifications.Services;

internal interface INotificationInboxService : IApplicationService
{
    Task<(int Resolved, int Stale, int RetiredSource)> PurgeExpiredAsync(CancellationToken ct = default);
    Task<NotificationInboxResult> GetInboxAsync(CancellationToken ct = default, bool badgeOnly = false);
    Task<bool> MarkReadAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default);
    Task<string?> ClickThroughAsync(Guid id, CancellationToken ct = default);
}

internal sealed record NotificationRowDto(
    Guid Id, string Title, string? Body, string? ActionUrl, NotificationPriority Priority,
    string Source, NotificationClass Class, Instant CreatedAt, bool IsRead);

internal sealed record NotificationInboxResult(
    IReadOnlyList<NotificationRowDto> Unread, IReadOnlyList<NotificationRowDto> History,
    IReadOnlyList<NotificationMeter> Meters, bool Incomplete);
