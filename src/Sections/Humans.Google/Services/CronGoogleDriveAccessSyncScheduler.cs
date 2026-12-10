using Humans.Base.Enums;
using Humans.Base.Interfaces;
using Humans.Google.Contracts;

namespace Humans.Google.Services;

internal sealed class CronGoogleDriveAccessSyncScheduler(
    ICronRunNow cron,
    IGoogleDriveActivityClient googleClient,
    ILogger<CronGoogleDriveAccessSyncScheduler> logger) : IGoogleDriveAccessSyncScheduler
{
    internal const string JobId = "google-drive-access-sync";

    public void Enqueue(string folderId)
    {
        if (!googleClient.IsConfigured)
        {
            logger.LogInformation(
                "Skipping scoped Google Drive access sync for folder {FolderId} because Google Workspace is not configured",
                folderId);
            return;
        }

        cron.Run<IGoogleDriveSync>(JobId,
            (sync, ct) => sync.ReconcileOneAsync(folderId, SyncAction.Execute, ct, GoogleSyncSource.ManualSync));
    }
}
