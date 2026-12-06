using Humans.Base.Attributes;
using Humans.Base.Enums;

namespace Humans.Google.Contracts;

/// <summary>
/// Group membership only: Drive access removal waits for <c>GoogleResourceReconciliationJob</c>.
/// </summary>
public interface IGoogleGroupSync
{
    /// <summary>Deferred. Call after the DB commit.</summary>
    Task RequestSyncAsync(string groupKey, CancellationToken ct = default, GoogleSyncSource syncSource = GoogleSyncSource.ScheduledSync);

    /// <summary>
    /// Execute applies changes per the admin-configured <c>SyncMode</c>; Preview mutates nothing.
    /// <paramref name="syncSource"/> is recorded on the logs and carried into scoped retries.
    /// </summary>
    [ExternalWrite]
    Task<SyncPreviewResult> ReconcileAllAsync(
        SyncAction action,
        CancellationToken ct = default,
        GoogleSyncSource syncSource = GoogleSyncSource.ScheduledSync);
}
