using Humans.Base.Interfaces.Repositories;
using Humans.Cron.Domain;
using NodaTime;

namespace Humans.Cron.Data;

internal interface ICronRepository : IRepository
{
    Task AddAsync(CronRun run, CancellationToken ct = default);

    Task FinishAsync(Guid id, CronRunResult result, string? errorType, Instant finishedAt, CancellationToken ct = default);

    /// <summary>Each job's newest run.</summary>
    Task<IReadOnlyList<CronRun>> GetLatestPerJobAsync(CancellationToken ct = default);

    Task<IReadOnlyList<CronRun>> GetRunsAsync(string jobId, int take, CancellationToken ct = default);

    /// <summary>Failed and interrupted runs, as <c>/Cron</c> counts failures.</summary>
    Task<IReadOnlyList<CronRun>> GetFailedSinceAsync(Instant since, CancellationToken ct = default);

    /// <summary>Marks every run still showing as running interrupted; returns how many.</summary>
    Task<int> MarkRunningInterruptedAsync(Instant finishedAt, CancellationToken ct = default);

    Task<int> DeleteStartedBeforeAsync(Instant cutoff, CancellationToken ct = default);
}
