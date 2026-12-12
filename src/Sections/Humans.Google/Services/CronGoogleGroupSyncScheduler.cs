using Humans.Base.Enums;
using Humans.Base.Interfaces;
using Humans.Google.Contracts;

namespace Humans.Google.Services;

internal sealed class CronGoogleGroupSyncScheduler(
    ICronRunNow cron,
    IGoogleDriveActivityClient googleClient,
    ILogger<CronGoogleGroupSyncScheduler> logger) : IGoogleGroupSyncScheduler
{
    internal const string JobId = "google-group-sync";

    public void Enqueue(string groupKey, GoogleSyncSource syncSource = GoogleSyncSource.ScheduledSync)
    {
        if (!googleClient.IsConfigured)
        {
            logger.LogInformation(
                "Skipping scoped Google Group sync for {GroupKey} because Google Workspace is not configured",
                groupKey);
            return;
        }

        cron.Run<IGoogleGroupSyncManagement>(JobId,
            (sync, ct) => sync.ReconcileOneAsync(groupKey, SyncAction.Execute, ct, 0, true, syncSource));
    }

    public void Schedule(string groupKey, TimeSpan delay, int retryAttempt, GoogleSyncSource syncSource = GoogleSyncSource.ScheduledSync)
    {
        if (!googleClient.IsConfigured)
        {
            logger.LogInformation(
                "Skipping scoped Google Group sync retry for {GroupKey} because Google Workspace is not configured",
                groupKey);
            return;
        }

        cron.RunAfter<IGoogleGroupSyncManagement>(JobId, delay,
            (sync, ct) => sync.ReconcileOneAsync(groupKey, SyncAction.Execute, ct, retryAttempt, true, syncSource));
    }
}
