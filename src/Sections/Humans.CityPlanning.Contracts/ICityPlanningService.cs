using Humans.Base.Interfaces;

namespace Humans.CityPlanning.Contracts;

public interface ICityPlanningService : IApplicationService
{
    /// <summary>
    /// Whether barrio leads may place containers for the event. An event with no settings row reads as closed.
    /// </summary>
    Task<bool> IsContainerPlacementOpenAsync(Guid eventSettingsId, CancellationToken cancellationToken = default);

    Task<bool> IsCityPlanningTeamMemberAsync(Guid userId, CancellationToken cancellationToken = default);
}
