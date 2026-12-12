using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Notifications.Contracts;

/// <summary>For <c>/api/backdoor/notifications</c>. Polling never marks a row read, dismisses or resolves it.</summary>
public interface INotificationInboxRead : IApplicationService
{
    /// <summary>The signed-in caller's unread rows and visible meters; nobody and system callers get none.</summary>
    Task<NotificationInboxSnapshot> GetUnreadInboxAsync(CancellationToken ct = default);
}

public sealed record NotificationInboxSnapshot(
    IReadOnlyList<UnreadNotificationDto> Notifications,
    IReadOnlyList<NotificationMeterDto> Meters)
{
    /// <summary>Consumers unable to show partial results must ask the caller to retry.</summary>
    public bool Incomplete { get; init; }
}

/// <summary><paramref name="IsUnread"/> is always true today; kept so a consumer need not infer it.</summary>
public sealed record UnreadNotificationDto(
    Instant CreatedAt,
    string Source,
    string Title,
    string? ActionUrl,
    NotificationPriority Priority,
    NotificationClass Class,
    bool IsUnread);

public sealed record NotificationMeterDto(string Title, int Count, string ActionUrl)
{
    public int Priority { get; init; }
}
