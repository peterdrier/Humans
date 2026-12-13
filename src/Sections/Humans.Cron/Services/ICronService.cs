using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Humans.Cron.Models;
using NodaTime;

namespace Humans.Cron.Services;

internal interface ICronService : IApplicationService
{
    Task StartRunAsync(Guid runId, string jobId, CronRunTrigger trigger, CancellationToken ct = default);

    /// <summary>An Admin's Run now: refuses anyone else, starts the job unless it is running, and audits who started it.</summary>
    Task<RunNowResult> RunNowAsync(string jobId, CancellationToken ct = default);

    Task FinishRunAsync(Guid runId, CronRunResult result, string? errorType, CancellationToken ct = default);

    /// <summary>A tick that found the job's previous run still going.</summary>
    Task RecordSkippedAsync(string jobId, CancellationToken ct = default);

    /// <summary>The scheduled jobs whose schedule fell due between their last run and <paramref name="until"/>, each once.</summary>
    Task<IReadOnlyList<CronJob>> GetMissedAsync(Instant until, CancellationToken ct = default);

    /// <summary>Runs the app stopped in the middle of are interrupted, not running.</summary>
    Task CloseInterruptedRunsAsync(CancellationToken ct = default);

    Task<int> PruneAsync(CancellationToken ct = default);

    Task<CronOverview> GetOverviewAsync(CancellationToken ct = default);

    Task<CronJobRuns?> GetJobRunsAsync(string jobId, CancellationToken ct = default);

    /// <summary>Failed and interrupted runs that started within <paramref name="within"/> of now, by job id, newest first.</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<CronRunRow>>> GetFailedRunsAsync(
        Duration within, CancellationToken ct = default);
}

internal enum RunNowResult
{
    NotFound,
    Started,
    AlreadyRunning,
}
