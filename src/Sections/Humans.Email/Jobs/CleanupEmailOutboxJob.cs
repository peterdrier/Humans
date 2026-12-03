using Hangfire;
using Humans.Base.Interfaces;
using Humans.Email.Services;

namespace Humans.Email.Jobs;

[DisableConcurrentExecution(timeoutInSeconds: 300)]
internal sealed class CleanupEmailOutboxJob(
    IEmailOutboxManagement outbox,
    ILogger<CleanupEmailOutboxJob> logger) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var deletedCount = await outbox.PurgeExpiredAsync(cancellationToken);

            logger.LogInformation(
                "CleanupEmailOutboxJob deleted {Count} sent messages", deletedCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Email outbox cleanup cancelled during shutdown");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error cleaning up email outbox");
            throw;
        }
    }
}
