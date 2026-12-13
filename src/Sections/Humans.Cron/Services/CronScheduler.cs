using Humans.Base.Authorization;
using Humans.Cron.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NodaTime;

namespace Humans.Cron.Services;

/// <summary>
/// The clock: starts each scheduled job when its cron falls due (UTC). Database migrations finish in
/// <c>StartingAsync</c>, before this starts.
/// </summary>
internal sealed class CronScheduler(
    CronJobs jobs,
    CronRunner runner,
    IServiceScopeFactory scopes,
    ISystemCallerScope systemCaller,
    IClock clock,
    ILogger<CronScheduler> logger) : BackgroundService
{
    /// <summary>Wakes at least this often, so a clock change cannot leave the loop asleep past a due job.</summary>
    private static readonly Duration LongestSleep = Duration.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var caller = systemCaller.Enter(nameof(CronScheduler));
        // One cutoff for catch-up and the schedule, so a due time during start-up falls to exactly one of them.
        var cutoff = clock.GetCurrentInstant();
        await StartUpAsync(cutoff, stoppingToken);

        var next = jobs.Scheduled
            .Select(j => (Job: j, At: j.NextAfter(cutoff)))
            .Where(x => x.At is not null)
            .ToDictionary(x => x.Job, x => x.At!.Value);
        logger.LogInformation("Cron scheduled {Count} job(s)", next.Count);

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.GetCurrentInstant();
            foreach (var job in next.Where(x => x.Value <= now).Select(x => x.Key).ToList())
            {
                runner.TryStart(job, CronRunTrigger.Schedule);
                if (job.NextAfter(now) is { } at)
                    next[job] = at;
                else
                    next.Remove(job);
            }

            if (next.Count == 0)
            {
                await Task.Delay(Timeout.Infinite, stoppingToken);
                return;
            }

            var sleep = Duration.Min(next.Values.Min() - clock.GetCurrentInstant(), LongestSleep);
            if (sleep > Duration.Zero)
                await Task.Delay(sleep.ToTimeSpan(), stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await runner.WaitForRunsAsync(cancellationToken);
    }

    /// <summary>Closes runs a previous process died in, then runs once each job whose schedule fell due while it was down.</summary>
    private async Task StartUpAsync(Instant cutoff, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var cron = scope.ServiceProvider.GetRequiredService<ICronService>();
            await cron.CloseInterruptedRunsAsync(ct);
            foreach (var job in await cron.GetMissedAsync(cutoff, ct))
            {
                logger.LogInformation("Cron job {JobId} fell due while the app was down; running it now", job.Id);
                runner.TryStart(job, CronRunTrigger.CatchUp);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Cron could not catch up on missed runs; the schedule carries on");
        }
    }
}
