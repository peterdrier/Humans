using Humans.Base.Data;
using Humans.Notifications.Domain;
using Humans.Notifications.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.Notifications.Data;

internal sealed class NotificationRepository(IDbContextFactory<NotificationsDbContext> factory) : SectionRepository<NotificationsDbContext>(factory), INotificationRepository
{
    public async Task AddRangeAsync(IReadOnlyList<Notification> notifications, CancellationToken ct = default)
    {
        if (notifications.Count == 0) return;
        await using var ctx = await CreateDbContextAsync(ct);
        var prompts = notifications.Where(n => n.Class == NotificationClass.Actionable).ToList();
        if (prompts.Count == 0)
        {
            ctx.Notifications.AddRange(notifications);
        }
        else
        {
            var keys = prompts.Select(n => n.SourceKey).Distinct(StringComparer.Ordinal).ToList();
            var users = prompts.Select(n => n.Recipients.Single().UserId).ToList();
            var open = await ctx.NotificationRecipients
                .Include(r => r.Notification)
                .Where(r => users.Contains(r.UserId) && r.Notification.ResolvedAt == null &&
                    r.Notification.Class == NotificationClass.Actionable && keys.Contains(r.Notification.SourceKey))
                .ToListAsync(ct);
            var active = open.ToLookup(r => (r.UserId, r.Notification.Source, r.Notification.SourceKey));
            foreach (var delivery in notifications)
            {
                var existing = active[(delivery.Recipients.Single().UserId, delivery.Source, delivery.SourceKey)];
                if (delivery.Class != NotificationClass.Actionable || !existing.Any())
                {
                    ctx.Notifications.Add(delivery);
                    continue;
                }

                // Repeated sends update the copy without renewing the occurrence or clearing ReadAt.
                foreach (var recipient in existing)
                {
                    var current = recipient.Notification;
                    current.Title = delivery.Title;
                    current.Body = delivery.Body;
                    current.Priority = delivery.Priority;
                    current.ActionUrl = delivery.ActionUrl;
                    current.ActionLabel = delivery.ActionLabel;
                }
            }
        }
        await ctx.SaveChangesAsync(ct);
    }

    public async Task MarkReadAsync(
        Guid userId, IReadOnlyList<Guid> ids, Instant now, CancellationToken ct = default)
    {
        if (ids.Count == 0) return;
        await using var ctx = await CreateDbContextAsync(ct);
        var unread = await ctx.NotificationRecipients
            .Where(r => r.UserId == userId && ids.Contains(r.NotificationId) &&
                        r.ReadAt == null && r.Notification.ResolvedAt == null)
            .ToListAsync(ct);
        foreach (var recipient in unread)
            recipient.ReadAt = now;

        await ctx.SaveChangesAsync(ct);
    }

    public async Task ResolveBySourceAsync(
        Guid userId, string source, Instant now, CancellationToken ct = default, string? sourceKey = null)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var notifications = await ctx.Notifications
            .Where(n => n.Source == source
                        && (sourceKey == null || n.SourceKey == sourceKey)
                        && n.ResolvedAt == null
                        && n.Recipients.Any(r => r.UserId == userId))
            .ToListAsync(ct);

        await PersistResolutionAsync(ctx, notifications, now, userId, ct);
    }

    public async Task ResolveBySourceKeyAsync(
        string source, string sourceKey, Instant now,
        Guid? resolvedByUserId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var notifications = await ctx.Notifications
            .Where(n => n.Source == source
                        && n.SourceKey == sourceKey
                        && n.ResolvedAt == null)
            .ToListAsync(ct);

        await PersistResolutionAsync(ctx, notifications, now, resolvedByUserId, ct);
    }

    private static async Task PersistResolutionAsync(
        NotificationsDbContext ctx, IReadOnlyCollection<Notification> notifications,
        Instant now, Guid? resolvedByUserId, CancellationToken ct)
    {
        if (notifications.Count == 0) return;

        foreach (var notification in notifications)
        {
            notification.ResolvedAt = now;
            notification.ResolvedByUserId = resolvedByUserId;
        }

        await ctx.SaveChangesAsync(ct);
    }

    public async Task<int> DeleteUnresolvedBySourcesAsync(
        IReadOnlyList<string> sources, CancellationToken ct = default)
    {
        if (sources.Count == 0) return 0;

        await using var ctx = await CreateDbContextAsync(ct);
        var toDelete = await ctx.Notifications
            .Include(n => n.Recipients)
            .Where(n => n.ResolvedAt == null && sources.Contains(n.Source))
            .ToListAsync(ct);

        if (toDelete.Count == 0) return 0;

        ctx.Notifications.RemoveRange(toDelete);
        await ctx.SaveChangesAsync(ct);
        return toDelete.Count;
    }

    public async Task<int> DeleteResolvedOlderThanAsync(Instant resolvedCutoff, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var toDelete = await ctx.Notifications
            .Where(n => n.ResolvedAt != null && n.ResolvedAt < resolvedCutoff)
            .ToListAsync(ct);

        if (toDelete.Count == 0) return 0;

        ctx.Notifications.RemoveRange(toDelete);
        await ctx.SaveChangesAsync(ct);
        return toDelete.Count;
    }

    public async Task<int> DeleteUnresolvedOlderThanAsync(
        Instant createdCutoff, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        var toDelete = await ctx.Notifications
            .Include(n => n.Recipients)
            .Where(n => n.ResolvedAt == null &&
                        n.CreatedAt < createdCutoff)
            .ToListAsync(ct);

        if (toDelete.Count == 0) return 0;

        ctx.Notifications.RemoveRange(toDelete);
        await ctx.SaveChangesAsync(ct);
        return toDelete.Count;
    }

    public async Task<IReadOnlyList<NotificationRecipient>> GetDeliveriesAsync(
        Guid userId, Instant cutoff, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.NotificationRecipients.AsNoTracking()
            .Include(r => r.Notification)
            .Where(r => r.UserId == userId && r.Notification.CreatedAt >= cutoff)
            .ToListAsync(ct), ct);

    public async Task<IReadOnlyList<NotificationRecipient>> GetAllForUserContributorAsync(
        Guid userId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);
        return await ctx.NotificationRecipients
            .AsNoTracking()
            .Include(nr => nr.Notification)
            .Where(nr => nr.UserId == userId)
            // arch:db-sort-ok GDPR export: sole caller is IUserDataContributor.ContributeForUserAsync; no controller-layer caller can re-sort the exported slice
            .OrderByDescending(nr => nr.Notification.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<int> EraseForUserAsync(Guid userId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);

        var own = await ctx.NotificationRecipients
            .Where(nr => nr.UserId == userId)
            .ToListAsync(ct);
        ctx.NotificationRecipients.RemoveRange(own);

        // A notification addressed only to this human carries their title/body — take it with them.
        var notificationIds = own.Select(nr => nr.NotificationId).Distinct().ToList();
        var stillAddressed = await ctx.NotificationRecipients
            .Where(nr => notificationIds.Contains(nr.NotificationId) && nr.UserId != userId)
            .Select(nr => nr.NotificationId)
            .Distinct()
            .ToListAsync(ct);
        var orphanIds = notificationIds.Except(stillAddressed).ToList();
        var orphans = await ctx.Notifications
            .Where(n => orphanIds.Contains(n.Id))
            .ToListAsync(ct);
        ctx.Notifications.RemoveRange(orphans);

        var resolved = await ctx.Notifications
            .Where(n => n.ResolvedByUserId == userId)
            .ToListAsync(ct);
        foreach (var n in resolved.Where(n => !orphanIds.Contains(n.Id)))
        {
            n.ResolvedByUserId = null;
        }

        return await ctx.SaveChangesAsync(ct);
    }

    public async Task ReassignRecipientsToUserAsync(
        Guid sourceUserId, Guid targetUserId, CancellationToken ct = default)
    {
        await using var ctx = await CreateDbContextAsync(ct);

        var sourceRows = await ctx.NotificationRecipients
            .Where(nr => nr.UserId == sourceUserId)
            .ToListAsync(ct);

        var target = await ctx.NotificationRecipients
            .Where(nr => nr.UserId == targetUserId)
            .ToDictionaryAsync(nr => nr.NotificationId, ct);

        foreach (var src in sourceRows)
        {
            ctx.NotificationRecipients.Remove(src);

            if (target.TryGetValue(src.NotificationId, out var survivor))
            {
                survivor.ReadAt ??= src.ReadAt;
                continue;
            }

            ctx.NotificationRecipients.Add(new NotificationRecipient
            {
                NotificationId = src.NotificationId,
                UserId = targetUserId,
                ReadAt = src.ReadAt,
            });
        }

        // So "Resolved by" keeps pointing at a live user rather than a tombstone.
        var resolvedBySource = await ctx.Notifications
            .Where(n => n.ResolvedByUserId == sourceUserId)
            .ToListAsync(ct);
        foreach (var n in resolvedBySource)
        {
            n.ResolvedByUserId = targetUserId;
        }

        await ctx.SaveChangesAsync(ct);
    }
}
