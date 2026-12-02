using Hangfire;
using Humans.Base.Interfaces;
using Humans.Notifications.Services;

namespace Humans.Notifications.Jobs;

[DisableConcurrentExecution(timeoutInSeconds: 300)]
internal sealed class CleanupNotificationsJob(
    INotificationInboxService notifications,
    ILogger<CleanupNotificationsJob> logger) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var (resolvedDeleted, staleDeleted, retiredDeleted) =
                await notifications.PurgeExpiredAsync(cancellationToken);

            logger.LogInformation(
                "CleanupNotificationsJob: deleted {ResolvedCount} resolved, {StaleCount} stale informational, and {RetiredCount} retired-source notifications",
                resolvedDeleted, staleDeleted, retiredDeleted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Notification retention cancelled during shutdown");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error cleaning up notifications");
            throw;
        }
    }
}
