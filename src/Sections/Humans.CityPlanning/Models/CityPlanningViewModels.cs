using Humans.CityPlanning.Services;
using Humans.Containers.Contracts;

namespace Humans.CityPlanning.Models;

internal sealed class OrgContainerIndexViewModel
{
    public Guid EventId { get; set; }
    public string EventName { get; set; } = string.Empty;
    public bool IsContainerPlacementOpen { get; set; }
    public bool IsActiveEvent { get; set; }
    public List<ContainerCampGroup> BarrioGroups { get; set; } = [];
}

internal sealed class ContainerMapViewModel
{
    public Guid EventId { get; set; }
    public string EventName { get; set; } = string.Empty;
    public bool IsMapAdmin { get; set; }
    public string UserCampId { get; set; } = string.Empty; // empty when the user has no lead camp for the event
    public string CampSlug { get; set; } = string.Empty; // empty for admins
    public string CampName { get; set; } = string.Empty; // empty for admins
}

internal sealed class CityPlanningIndexViewModel
{
    public Guid EventId { get; set; }
    public bool IsMapAdmin { get; set; }
    public bool IsBarrioLead { get; set; }
    public BarrioPlacementState PlacementState { get; set; }
    public bool IsContainerPlacementOpen { get; set; }
}

internal sealed class CityPlanningBarrioMapViewModel
{
    public BarrioPlacementState PlacementState { get; set; }
    public bool IsMapAdmin { get; set; }
    public string UserCampSeasonId { get; set; } = string.Empty;

    public List<CampSeasonSummaryDto> SeasonsWithoutCampPolygon { get; set; } =
        [];

    /// <summary>
    /// Each day null when unset. A tuple, not a type, because Camps' Details page renders the same partial and sees
    /// only the contracts.
    /// </summary>
    public (NodaTime.LocalDate? OpensOn, NodaTime.LocalDate? ClosesOn, NodaTime.LocalDate? ChangeableUntilOn) PlacementSchedule { get; set; }
}
