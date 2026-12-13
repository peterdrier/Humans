using Humans.Base.Interfaces;

namespace Humans.Notifications.Contracts;

/// <summary>
/// A section's live counts for the viewer's notification meters. Notifications asks every registered contributor
/// on each read and never reaches into the section's data, so the count and its caching stay with the owner.
/// Return only meters whose count is above zero.
/// </summary>
public interface INotificationMeterContributor : IFanout
{
    /// <summary>The viewer's meters with a count above zero.</summary>
    /// <param name="viewerId">The signed-in caller's account (the survivor for a merged one), read by Notifications.
    /// Check the viewer's roles through Auth, never through claims.</param>
    /// <param name="ct">Cancels the read.</param>
    Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(Guid viewerId, CancellationToken ct = default);
}
