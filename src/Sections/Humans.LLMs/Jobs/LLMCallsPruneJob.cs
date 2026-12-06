using Humans.Base.Interfaces;
using Humans.LLMs.Services;

namespace Humans.LLMs.Jobs;

/// <summary>Keeps <c>llm_calls</c> to the last 90 days.</summary>
internal sealed class LLMCallsPruneJob(ILLMsCallLogService log, ILogger<LLMCallsPruneJob> logger) : IRecurringJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var deleted = await log.PruneAsync(cancellationToken);
        logger.LogInformation("Deleted {Count} model call(s) older than 90 days", deleted);
    }
}
