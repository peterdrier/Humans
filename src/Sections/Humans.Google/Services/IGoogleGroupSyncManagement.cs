using Humans.Base.Attributes;
using Humans.Base.Enums;
using Humans.Google.Contracts;

namespace Humans.Google.Services;

internal interface IGoogleGroupSyncManagement : IGoogleGroupSync
{
    /// <summary>A scoped execute that hits a Google API failure reschedules itself after the retry delay, up to the cap.</summary>
    [ExternalWrite]
    Task<ResourceSyncDiff> ReconcileOneAsync(
        string groupKey,
        SyncAction action,
        CancellationToken ct = default,
        int retryAttempt = 0,
        bool scheduleRetries = true,
        GoogleSyncSource syncSource = GoogleSyncSource.ScheduledSync);
}
