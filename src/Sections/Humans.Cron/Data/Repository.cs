using Humans.Base.Data;
using Humans.Cron.Domain;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.Cron.Data;

internal sealed class Repository(IDbContextFactory<CronDbContext> factory)
    : SectionRepository<CronDbContext>(factory), ICronRepository
{
    public Task AddAsync(CronRun run, CancellationToken ct = default) => InsertAsync(run, ct);

    public Task FinishAsync(
        Guid id, CronRunResult result, string? errorType, Instant finishedAt, CancellationToken ct = default) =>
        RunAsync(ctx => ctx.CronRuns.Where(r => r.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Result, result)
            .SetProperty(r => r.ErrorType, errorType)
            .SetProperty(r => r.FinishedAt, finishedAt), ct), ct);

    public async Task<IReadOnlyList<CronRun>> GetLatestPerJobAsync(CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.CronRuns.AsNoTracking()
            .GroupBy(r => r.JobId)
            .Select(g => g.OrderByDescending(r => r.StartedAt).First()) // arch:db-sort-ok picks the newest, not display order
            .ToListAsync(ct), ct);

    public async Task<IReadOnlyList<CronRun>> GetRunsAsync(string jobId, int take, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.CronRuns.AsNoTracking()
            .Where(r => r.JobId == jobId)
            .OrderByDescending(r => r.StartedAt) // arch:db-sort-ok picks the newest runs for Take
            .Take(take)
            .ToListAsync(ct), ct);

    public async Task<IReadOnlyList<CronRun>> GetFailedSinceAsync(Instant since, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.CronRuns.AsNoTracking()
            .Where(r => (r.Result == CronRunResult.Failed || r.Result == CronRunResult.Interrupted) && r.StartedAt >= since)
            .ToListAsync(ct), ct);

    public Task<int> MarkRunningInterruptedAsync(Instant finishedAt, CancellationToken ct = default) =>
        RunAsync(ctx => ctx.CronRuns.Where(r => r.Result == CronRunResult.Running).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Result, CronRunResult.Interrupted)
            .SetProperty(r => r.FinishedAt, finishedAt), ct), ct);

    public Task<int> DeleteStartedBeforeAsync(Instant cutoff, CancellationToken ct = default) =>
        RunAsync(ctx => ctx.CronRuns.Where(r => r.StartedAt < cutoff).ExecuteDeleteAsync(ct), ct);
}
