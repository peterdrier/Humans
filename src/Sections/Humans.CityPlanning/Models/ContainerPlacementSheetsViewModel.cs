using Humans.CityPlanning.Services;
using Humans.Containers.Contracts;

namespace Humans.CityPlanning.Models;

internal sealed record ContainerPlacementSheetsViewModel(
    Guid EventId,
    string EventName,
    IReadOnlyList<ContainerWithPlacement> Containers,
    IReadOnlyList<CampPolygonDto> Camps,
    string? LimitZoneGeoJson,
    string? OfficialZonesGeoJson);
