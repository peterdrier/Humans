using System.Collections.Concurrent;
using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Humans.Cron.Services;

/// <summary>
/// Runs one job at a time per job id, each in its own DI scope, off the request, and records each run. One process on
/// one server, so an in-process lock is the whole overlap guard: nothing is stored that could go stale.
/// </summary>
internal sealed class CronRunner(
    IServiceScopeFactory scopes,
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
    /// busy is recorded as skipped. <paramref name="work"/> replaces the job's <see cref="IRecurringJob.ExecuteAsync"/>.
    /// </summary>
    public Guid? TryStart(CronJob job, CronRunTrigger trigger, Func<IServiceProvider, CancellationToken, Task>? work = null)
    {
        var gate = _gates.GetOrAdd(job.Id, _ => new SemaphoreSlim(1, 1));
        if (!gate.Wait(0))
        {
            logger.LogInformation("Cron job {JobId} is still running; this {Trigger} does nothing", job.Id, trigger);
            if (trigger == CronRunTrigger.Schedule)
                Track(WithServiceAsync(s => s.RecordSkippedAsync(job.Id, CancellationToken.None), job.Id));
            return null;
        }

        var runId = Guid.NewGuid();
        Track(Task.Run(() => RunAsync(runId, job, trigger, work, gate)));
        return runId;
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
        // The app's shutdown signal, the same token Hangfire handed its jobs: a job checks it between units of work.
        var stopping = lifetime.ApplicationStopping;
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

    private void Track(Task task)
    {
        _inFlight.TryAdd(task, 0);
        _ = task.ContinueWith(t => _inFlight.TryRemove(t, out _), TaskScheduler.Default);
    }
}

/// <summary>Off on hosts that must not run jobs on a clock, such as test hosts. Run now still works.</summary>
internal sealed record CronSettings(bool SchedulerEnabled);
