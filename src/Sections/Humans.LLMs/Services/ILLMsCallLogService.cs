using Humans.Base.Interfaces;
using Humans.LLMs.Models;

namespace Humans.LLMs.Services;

/// <summary>The section's own reads of the call log: the dashboard, the health check and the prune job.</summary>
internal interface ILLMsCallLogService : IApplicationService
{
    Task<LLMsDashboard> GetDashboardAsync(CancellationToken ct = default);

    /// <summary>True while the newest call was refused for billing; the next successful call clears it.</summary>
    Task<bool> IsOutOfCreditAsync(CancellationToken ct = default);

    /// <summary>The model a call with no model of its own uses.</summary>
    Task<string> GetDefaultModelAsync(CancellationToken ct = default);

    Task SetDefaultModelAsync(string model, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Deletes calls older than 90 days; returns how many.</summary>
    Task<int> PruneAsync(CancellationToken ct = default);
}
