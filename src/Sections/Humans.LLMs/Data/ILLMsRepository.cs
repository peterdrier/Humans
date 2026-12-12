using Humans.Base.Interfaces.Repositories;
using Humans.LLMs.Domain;
using NodaTime;

namespace Humans.LLMs.Data;

internal interface ILLMsRepository : IRepository
{
    Task AddAsync(LLMCall call, CancellationToken ct = default);

    Task<IReadOnlyList<LLMCall>> GetSinceAsync(Instant since, CancellationToken ct = default);

    /// <summary>The newest call with one of <paramref name="outcomes"/>.</summary>
    Task<LLMCall?> GetLatestAsync(IReadOnlyCollection<LLMCallOutcome> outcomes, CancellationToken ct = default);

    Task<int> DeleteStartedBeforeAsync(Instant cutoff, CancellationToken ct = default);
}
