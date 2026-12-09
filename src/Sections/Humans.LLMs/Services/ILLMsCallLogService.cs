using Humans.Base.Interfaces;
using Humans.LLMs.Models;

namespace Humans.LLMs.Services;

/// <summary>The section's own reads of the call log: the dashboard, the health check and the prune job.</summary>
internal interface ILLMsCallLogService : IApplicationService
{
    Task<LLMsDashboard> GetDashboardAsync(CancellationToken ct = default);

    /// <summary>True while the newest call was refused for billing; the next successful call clears it.</summary>
    Task<bool> IsOutOfCreditAsync(CancellationToken ct = default);

    /// <summary>The family and effort a call with no model of its own uses, and the model and effort they resolve to now.</summary>
    Task<LLMsDefault> GetDefaultAsync(CancellationToken ct = default);

    /// <summary>False, and nothing saved, when the family or effort is not one the family's current model accepts.</summary>
    Task<bool> SetDefaultAsync(string family, string effort, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Deletes calls older than 90 days; returns how many.</summary>
    Task<int> PruneAsync(CancellationToken ct = default);
}
