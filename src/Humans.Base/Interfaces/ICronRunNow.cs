namespace Humans.Base.Interfaces;

/// <summary>
/// Starts a Cron job's run now, off the request, behind the same per-job lock as its scheduled runs, and records it in
/// the job's run history. For sections whose own buttons or events start a contributed job.
/// </summary>
public interface ICronRunNow
{
    /// <summary>
    /// Runs <paramref name="run"/> on a fresh <typeparamref name="TJob"/> as a run of <paramref name="jobId"/>. Returns
    /// false, and runs nothing, while that job is already running.
    /// </summary>
    bool Start<TJob>(string jobId, Func<TJob, CancellationToken, Task> run) where TJob : notnull;
}
