using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Cron.Services;

internal sealed class CronRunNow(CronJobs jobs, CronRunner runner) : ICronRunNow
{
    public bool Start<TJob>(string jobId, Func<TJob, CancellationToken, Task> run) where TJob : notnull
    {
        var job = jobs.FindRunnable(jobId)
            ?? throw new InvalidOperationException($"Cron does not run a job called '{jobId}'.");
        return runner.TryStart(job, CronRunTrigger.RunNow, (services, ct) => run(services.GetRequiredService<TJob>(), ct)) is not null;
    }
}
