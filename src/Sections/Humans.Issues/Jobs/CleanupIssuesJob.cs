using Humans.Base.Interfaces;
using Humans.Issues.Services;

namespace Humans.Issues.Jobs;

internal sealed class CleanupIssuesJob(IIssuesService issues, ILogger<CleanupIssuesJob> logger) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var deleted = await issues.PurgeExpiredAsync(cancellationToken);

        logger.LogInformation("CleanupIssuesJob: deleted {Count} expired issues", deleted);
    }
}
