using Hangfire;
using Humans.Base.Interfaces;
using Humans.Issues.Services;

namespace Humans.Issues.Jobs;

/// <summary>
/// Hangfire rewrites the stored type string on every startup, so the job id, not the type, is the stable key.
/// </summary>
[DisableConcurrentExecution(timeoutInSeconds: 300)]
internal sealed class CleanupIssuesJob(IIssuesService issues, ILogger<CleanupIssuesJob> logger)
    : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var deleted = await issues.PurgeExpiredAsync(cancellationToken);

            logger.LogInformation(
                "CleanupIssuesJob: deleted {Count} expired issues",
                deleted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Issue retention cancelled during shutdown");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error cleaning up expired issues");
            throw;
        }
    }
}
