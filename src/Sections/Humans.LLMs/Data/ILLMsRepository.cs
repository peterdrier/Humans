using Humans.Base.Interfaces.Repositories;
using Humans.LLMs.Domain;
using NodaTime;

namespace Humans.LLMs.Data;

internal interface ILLMsRepository : IRepository
{
    Task AddAsync(LLMCall call, CancellationToken ct = default);

    Task<IReadOnlyList<LLMCall>> GetSinceAsync(Instant since, CancellationToken ct = default);

    Task<LLMCall?> GetLatestAsync(CancellationToken ct = default);

    Task<int> DeleteStartedBeforeAsync(Instant cutoff, CancellationToken ct = default);
}
