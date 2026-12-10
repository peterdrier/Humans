namespace Humans.Base.Interfaces;

/// <summary>
/// Runs one of a section's Cron jobs now, off the request, and records it in the job's run history. One run of a job at
/// a time: a run asked for while the job is running starts when that one ends. For buttons and for one-off work, which
/// a section contributes as a job with no schedule.
/// </summary>
public interface ICronRunNow
{
    /// <summary>Runs <paramref name="run"/> on a <typeparamref name="TJob"/> from a fresh scope, as a run of <paramref name="jobId"/>.</summary>
    void Run<TJob>(string jobId, Func<TJob, CancellationToken, Task> run) where TJob : notnull;

    /// <summary>
    /// <see cref="Run{TJob}"/> after <paramref name="delay"/>. The wait lives in memory only, so a restart drops it.
    /// </summary>
    void RunAfter<TJob>(string jobId, TimeSpan delay, Func<TJob, CancellationToken, Task> run) where TJob : notnull;
}
