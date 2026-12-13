using Humans.Notifications.Data;
using Humans.Base.Extensions;
using Humans.Gdpr.Contracts;
using Humans.Notifications.Domain;
using Humans.Notifications.Contracts;
using NodaTime;

namespace Humans.Notifications.Services;

internal sealed class NotificationInboxService(
    INotificationRepository repo,
    NotificationSourceRegistry sources,
    IClock clock,
    NotificationsCaller caller,
    NotificationMeterProvider provider) : INotificationInboxService, IUserDataContributor
{
    internal const string Notifications = "Notifications";
    private static readonly Duration DeliveryWindow = Duration.FromDays(30);

    public async Task<NotificationInboxResult> GetInboxAsync(CancellationToken ct = default, bool badgeOnly = false)
    {
        if (await caller.GetUserIdAsync(ct) is not { } viewer)
            return new([], [], [], false);

        var deliveries = await GetDeliveriesAsync(viewer, ct);
        var candidates = deliveries.Where(IsCurrent).ToList();
        var needsWork = !badgeOnly || candidates.Any(r =>
            r.ReadAt is null && r.Notification.Class == NotificationClass.Actionable);
        var meters = needsWork ? await provider.GetMetersAsync(ct) : [];
        var visible = Match(candidates, meters);
        return new(visible.Where(r => !r.IsRead).ToList(),
            visible.Where(r => r.IsRead && r.Class == NotificationClass.Informational).ToList(),
            meters, needsWork && provider.Incomplete);
    }

    private Task<IReadOnlyList<NotificationRecipient>> GetDeliveriesAsync(Guid viewer, CancellationToken ct) =>
        repo.GetDeliveriesAsync(viewer, clock.GetCurrentInstant() - DeliveryWindow, ct);

    private bool IsCurrent(NotificationRecipient recipient) =>
        recipient.Notification.ResolvedAt is null && !IsRetired(recipient.Notification);

    private bool IsRetired(Notification notification) =>
        notification.TargetGroupName is not null || sources.RetiredNames.Contains(notification.Source, StringComparer.Ordinal);

    private static List<NotificationRowDto> Match(
        IEnumerable<NotificationRecipient> candidates, IReadOnlyList<NotificationMeter> meters)
    {
        var links = new Dictionary<(string, string), string>();
        foreach (var meter in meters)
            foreach (var key in meter.PromptKeys)
                links.TryAdd(key, meter.ActionUrl);

        var rows = new List<NotificationRowDto>();
        // An account merge can leave two deliveries for the same open occurrence.
        foreach (var group in candidates.GroupBy(r => r.Notification.Class == NotificationClass.Actionable
                     ? (r.Notification.Source, r.Notification.SourceKey, Guid.Empty)
                     : (r.Notification.Source, null, r.NotificationId)))
        {
            var n = group.MinBy(r => r.Notification.CreatedAt)!.Notification;
            var url = n.ActionUrl;
            if (n.Class == NotificationClass.Actionable &&
                (string.IsNullOrWhiteSpace(n.SourceKey) || !links.TryGetValue((n.Source, n.SourceKey), out url)))
                continue;

            rows.Add(new(n.Id, n.Title, n.Body, NotificationMeterProvider.IsLocal(url) ? url : null,
                n.Priority, n.Source, n.Class, n.CreatedAt, group.Any(r => r.ReadAt is not null)));
        }
        return rows;
    }

    public async Task<bool> MarkReadAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default) =>
        (await AcknowledgeAsync(ids, follow: false, ct)).Accepted;

    public async Task<string?> ClickThroughAsync(Guid id, CancellationToken ct = default) =>
        (await AcknowledgeAsync([id], follow: true, ct)).Url;

    private async Task<(bool Accepted, string? Url)> AcknowledgeAsync(
        IReadOnlyList<Guid> ids, bool follow, CancellationToken ct)
    {
        if (ids.Count == 0 || ids.Contains(Guid.Empty) || await caller.GetUserIdAsync(ct) is not { } viewer)
            return (false, null);

        var delivered = await GetDeliveriesAsync(viewer, ct);
        var selection = ids.ToHashSet();
        if (!selection.IsSubsetOf(delivered.Select(r => r.NotificationId)))
            return (false, null);

        var candidates = delivered.Where(IsCurrent).ToList();
        var meters = candidates.Any(r => selection.Contains(r.NotificationId) &&
            r.Notification.Class == NotificationClass.Actionable) ? await provider.GetMetersAsync(ct) : [];
        var matches = Match(candidates, meters).Where(row => selection.Contains(row.Id)).ToList();
        var destination = follow ? matches.SingleOrDefault()?.ActionUrl : null;
        if (follow && destination is null) return (false, null);

        // A stale selection can include work that has ended. Only acknowledge still-visible deliveries.
        var visible = matches.Select(row => row.Id).ToHashSet();
        var keys = candidates.Where(r => visible.Contains(r.NotificationId) &&
            r.Notification.Class == NotificationClass.Actionable)
            .Select(r => (r.Notification.Source, r.Notification.SourceKey)).ToHashSet();
        var receiptIds = candidates.Where(r => visible.Contains(r.NotificationId) ||
            (r.Notification.Class == NotificationClass.Actionable && keys.Contains((r.Notification.Source, r.Notification.SourceKey))))
            .Select(r => r.NotificationId).ToList();
        await repo.MarkReadAsync(viewer, receiptIds, clock.GetCurrentInstant(), ct);
        return (true, destination);
    }

    private static readonly Duration ResolvedRetentionPeriod = Duration.FromDays(7);

    public async Task<(int Resolved, int Stale, int RetiredSource)> PurgeExpiredAsync(
        CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();

        var resolved = await repo.DeleteResolvedOlderThanAsync(now - ResolvedRetentionPeriod, ct);
        var stale = await repo.DeleteUnresolvedOlderThanAsync(
            now - DeliveryWindow, ct);
        // Retired sources have no resolution path left, so their unresolved rows are purged outright.
        var retired = await repo.DeleteUnresolvedBySourcesAsync(sources.RetiredNames, ct);

        return (resolved, stale, retired);
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        var recipients = await repo.GetAllForUserContributorAsync(userId, ct);

        var shaped = recipients.Select(nr => new
        {
            Title = IsRetired(nr.Notification) ? null : nr.Notification.Title,
            Body = IsRetired(nr.Notification) ? null : nr.Notification.Body,
            ActionUrl = IsRetired(nr.Notification) ? null : nr.Notification.ActionUrl,
            nr.Notification.Priority,
            nr.Notification.Source,
            CreatedAt = nr.Notification.CreatedAt.ToIso8601(),
            ReadAt = nr.ReadAt.ToIso8601(),
            ResolvedAt = nr.Notification.ResolvedAt.ToIso8601()
        }).ToList();

        return [new UserDataSlice(Notifications, shaped)];
    }

    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [Notifications] = null
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        repo.EraseForUserAsync(userId, ct);

}
