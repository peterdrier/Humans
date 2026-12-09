using Humans.Base.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Cron.Services;

internal sealed class CronRunNow(CronJobs jobs, CronRunner runner) : ICronRunNow
{
    public void Run<TJob>(string jobId, Func<TJob, CancellationToken, Task> run) where TJob : notnull =>
        RunAfter(jobId, TimeSpan.Zero, run);

    public void RunAfter<TJob>(string jobId, TimeSpan delay, Func<TJob, CancellationToken, Task> run) where TJob : notnull
    {
        var job = jobs.FindRunnable(jobId)
            ?? throw new InvalidOperationException($"Cron has no runnable job called '{jobId}'.");
        runner.Queue(job, delay, (services, ct) => run(services.GetRequiredService<TJob>(), ct));
    }
}
