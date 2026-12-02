using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Humans.Cron.Models;

namespace Humans.Cron.Services;

internal interface ICronService : IApplicationService
{
    Task<Guid> StartRunAsync(string jobId, CronRunTrigger trigger, CancellationToken ct = default);

    Task FinishRunAsync(Guid runId, CronRunResult result, string? errorType, CancellationToken ct = default);

    /// <summary>A tick that found the job's previous run still going.</summary>
    Task RecordSkippedAsync(string jobId, CancellationToken ct = default);

    /// <summary>The scheduled jobs whose schedule fell due while the app was down, each once.</summary>
    Task<IReadOnlyList<CronJob>> GetMissedAsync(CancellationToken ct = default);

    /// <summary>Runs the app stopped in the middle of are interrupted, not running.</summary>
    Task CloseInterruptedRunsAsync(CancellationToken ct = default);

    Task<int> PruneAsync(CancellationToken ct = default);

    Task<CronOverview> GetOverviewAsync(CancellationToken ct = default);

    Task<CronJobRuns?> GetJobRunsAsync(string jobId, CancellationToken ct = default);
}
