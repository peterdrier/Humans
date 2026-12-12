using System.Collections.Concurrent;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Humans.Cron.Services;

/// <summary>
/// Runs one job at a time per job id, each in its own DI scope, off the request, and records each run. One process on
/// one server, so an in-process lock is the whole overlap guard: nothing is stored that could go stale. A run is the
/// system caller named after its job class, never the person whose request started it.
/// </summary>
internal sealed class CronRunner(
    IServiceScopeFactory scopes,
    ISystemCallerScope systemCaller,
    IHostApplicationLifetime lifetime,
    CronSettings settings,
    ILogger<CronRunner> logger)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Task, byte> _inFlight = new();

    public bool SchedulerEnabled => settings.SchedulerEnabled;

    public bool IsRunning(string jobId) => _gates.TryGetValue(jobId, out var gate) && gate.CurrentCount == 0;

    /// <summary>
    /// Starts a run and returns its id, or null when the job's last run is still going. A scheduled tick that finds it
    /// busy is recorded as skipped.
    /// </summary>
    public Guid? TryStart(CronJob job, CronRunTrigger trigger)
    {
        var gate = Gate(job.Id);
        if (!gate.Wait(0))
        {
            logger.LogInformation("Cron job {JobId} is still running; this {Trigger} does nothing", job.Id, trigger);
            if (trigger == CronRunTrigger.Schedule)
                Track(WithServiceAsync(s => s.RecordSkippedAsync(job.Id, CancellationToken.None), job.Id));
            return null;
        }

        var runId = Guid.NewGuid();
        Track(RunDetachedAsync(() => RunAsync(runId, job, trigger, null, gate)));
        return runId;
    }

    /// <summary>
    /// Runs <paramref name="work"/> as a run of the job after <paramref name="delay"/>, once the job is free, in place of
    /// its <see cref="IRecurringJob.ExecuteAsync"/>. Nothing is stored until it starts, so a restart loses what was waiting.
    /// </summary>
    public void Queue(CronJob job, TimeSpan delay, Func<IServiceProvider, CancellationToken, Task> work)
    {
        var gate = Gate(job.Id);
        Track(RunDetachedAsync(async () =>
        {
            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, lifetime.ApplicationStopping);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            await gate.WaitAsync();
            await RunAsync(Guid.NewGuid(), job, CronRunTrigger.RunNow, work, gate);
        }));
    }

    /// <summary>Lets runs in flight finish on shutdown, so none is cut off with its scope disposed under it.</summary>
    public async Task WaitForRunsAsync(CancellationToken ct)
    {
        try
        {
            await Task.WhenAll(_inFlight.Keys).WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogWarning("Stopped waiting for {Count} cron run(s) to finish", _inFlight.Count);
        }
    }

    private async Task RunAsync(
        Guid runId, CronJob job, CronRunTrigger trigger, Func<IServiceProvider, CancellationToken, Task>? work, SemaphoreSlim gate)
    {
        // The app's shutdown signal: a job checks it between units of work.
        var stopping = lifetime.ApplicationStopping;
        using var caller = systemCaller.Enter(job.JobType.Name);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var cron = scope.ServiceProvider.GetRequiredService<ICronService>();
            await cron.StartRunAsync(runId, job.Id, trigger, CancellationToken.None);

            var (result, errorType) = await ExecuteAsync(scope.ServiceProvider, job, work, stopping);

            await cron.FinishRunAsync(runId, result, errorType, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cron could not record a run of {JobId}", job.Id);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(CronRunResult Result, string? ErrorType)> ExecuteAsync(
        IServiceProvider services, CronJob job, Func<IServiceProvider, CancellationToken, Task>? work, CancellationToken stopping)
    {
        try
        {
            if (work is not null)
                await work(services, stopping);
            else
                await ((IRecurringJob)services.GetRequiredService(job.JobType)).ExecuteAsync(stopping);
            return (CronRunResult.Succeeded, null);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            logger.LogWarning("Cron job {JobId} stopped with the app", job.Id);
            return (CronRunResult.Interrupted, null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cron job {JobId} failed", job.Id);
            return (CronRunResult.Failed, ex.GetType().Name);
        }
    }

    private async Task WithServiceAsync(Func<ICronService, Task> work, string jobId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await work(scope.ServiceProvider.GetRequiredService<ICronService>());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cron could not record a skipped run of {JobId}", jobId);
        }
    }

    /// <summary>Starts the work without the caller's execution context, so a run never sees the request that started it.</summary>
    private static Task RunDetachedAsync(Func<Task> work)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }

    private SemaphoreSlim Gate(string jobId) => _gates.GetOrAdd(jobId, _ => new SemaphoreSlim(1, 1));

    private void Track(Task task)
    {
        _inFlight.TryAdd(task, 0);
        _ = task.ContinueWith(t => _inFlight.TryRemove(t, out _), TaskScheduler.Default);
    }
}

/// <summary>Off on hosts that must not run jobs on a clock, such as test hosts. Run now still works.</summary>
internal sealed record CronSettings(bool SchedulerEnabled);
