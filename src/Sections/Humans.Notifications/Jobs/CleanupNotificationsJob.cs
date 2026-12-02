using Humans.Base.Interfaces;
using Humans.Notifications.Services;

namespace Humans.Notifications.Jobs;

internal sealed class CleanupNotificationsJob(
    INotificationInboxService notifications,
    ILogger<CleanupNotificationsJob> logger) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var (resolvedDeleted, staleDeleted, retiredDeleted) = await notifications.PurgeExpiredAsync(cancellationToken);

        logger.LogInformation(
            "CleanupNotificationsJob: deleted {ResolvedCount} resolved, {StaleCount} stale informational, and {RetiredCount} retired-source notifications",
            resolvedDeleted, staleDeleted, retiredDeleted);
    }
}
