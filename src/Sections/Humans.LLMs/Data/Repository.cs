using Humans.Base.Data;
using Humans.LLMs.Domain;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace Humans.LLMs.Data;

internal sealed class Repository(IDbContextFactory<LLMsDbContext> factory)
    : SectionRepository<LLMsDbContext>(factory), ILLMsRepository
{
    public Task AddAsync(LLMCall call, CancellationToken ct = default) => InsertAsync(call, ct);

    public async Task<IReadOnlyList<LLMCall>> GetSinceAsync(Instant since, CancellationToken ct = default) =>
        await RunAsync(ctx => ctx.LLMCalls.AsNoTracking().Where(c => c.StartedAt >= since).ToListAsync(ct), ct);

    public Task<LLMCall?> GetLatestAsync(IReadOnlyCollection<LLMCallOutcome>? outcomes = null, CancellationToken ct = default) =>
        RunAsync(ctx => ctx.LLMCalls.AsNoTracking()
            .Where(c => outcomes == null || outcomes.Contains(c.Outcome))
            .OrderByDescending(c => c.StartedAt) // arch:db-sort-ok picks the newest call
            .FirstOrDefaultAsync(ct), ct);

    public Task<int> DeleteStartedBeforeAsync(Instant cutoff, CancellationToken ct = default) =>
        RunAsync(ctx => ctx.LLMCalls.Where(c => c.StartedAt < cutoff).ExecuteDeleteAsync(ct), ct);
}
