using Humans.Shifts.Services.Dtos;
using Humans.Base.Interfaces;

namespace Humans.Shifts.Services;

internal interface IWorkloadService : IApplicationService
{
    /// <summary>Null when no event is active.</summary>
    Task<WorkloadReport?> GetForActiveEventAsync(CancellationToken ct = default);

    /// <summary>
    /// Active-event ticket holders with no confirmed or pending signup and no team role. Camp roles don't count.
    /// Null when no event is active.
    /// </summary>
    Task<IdleTicketHolders?> GetIdleTicketHoldersAsync(CancellationToken ct = default);
}
