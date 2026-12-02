using Humans.Base.Interfaces;
using Humans.Cron.Services;

namespace Humans.Cron.Jobs;

/// <summary>Keeps <c>cron_runs</c> to the last 90 days.</summary>
internal sealed class CronRunsPruneJob(ICronService cron, ILogger<CronRunsPruneJob> logger) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var deleted = await cron.PruneAsync(cancellationToken);
        logger.LogInformation("Deleted {Count} cron run(s) older than 90 days", deleted);
    }
}
