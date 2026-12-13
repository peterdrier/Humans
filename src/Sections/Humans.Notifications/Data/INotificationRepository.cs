using Humans.Notifications.Domain;
using NodaTime;
using Humans.Base.Interfaces.Repositories;

namespace Humans.Notifications.Data;

internal interface INotificationRepository : IRepository
{
    Task AddRangeAsync(IReadOnlyList<Notification> notifications, CancellationToken ct = default);

    Task MarkReadAsync(Guid userId, IReadOnlyList<Guid> ids, Instant now, CancellationToken ct = default);

    /// <summary>Resolves matching notifications shared with the user.</summary>
    Task ResolveBySourceAsync(
        Guid userId, string source, Instant now, CancellationToken ct = default, string? sourceKey = null);

    /// <summary>
    /// Across all recipients. A null
    /// <paramref name="resolvedByUserId"/> means no actor.
    /// </summary>
    Task ResolveBySourceKeyAsync(
        string source, string sourceKey, Instant now,
        Guid? resolvedByUserId, CancellationToken ct = default);

    /// <summary>For retired sources: nothing emits them and nothing can resolve them.</summary>
    Task<int> DeleteUnresolvedBySourcesAsync(
        IReadOnlyList<string> sources, CancellationToken ct = default);

    Task<int> DeleteResolvedOlderThanAsync(Instant resolvedCutoff, CancellationToken ct = default);

    Task<int> DeleteUnresolvedOlderThanAsync(
        Instant createdCutoff, CancellationToken ct = default);

    Task<IReadOnlyList<NotificationRecipient>> GetDeliveriesAsync(
        Guid userId, Instant cutoff, CancellationToken ct = default);

    /// <summary>Newest first, for the GDPR export.</summary>
    Task<IReadOnlyList<NotificationRecipient>> GetAllForUserContributorAsync(
        Guid userId, CancellationToken ct = default);

    /// <summary>
    /// GDPR Art. 17: also deletes notifications left with no recipients and clears the user's resolver attribution.
    /// </summary>
    Task<int> EraseForUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// A source row on a notification the target already has preserves either read receipt. Resolver attribution
    /// moves too.
    /// </summary>
    Task ReassignRecipientsToUserAsync(
        Guid sourceUserId,
        Guid targetUserId,
        CancellationToken ct = default);
}
