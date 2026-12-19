using Humans.Containers.Contracts;

namespace Humans.Containers.Models;

/// <summary>A container already on the city map, shown with <c>&lt;status-badge&gt;</c>.</summary>
internal enum ContainerPlacementState
{
    Placed,
}

internal sealed class ContainerIndexViewModel
{
    public string CampSlug { get; set; } = string.Empty;
    public string CampName { get; set; } = string.Empty;
    public List<ContainerDto> Containers { get; set; } = [];
    public Dictionary<Guid, ContainerPlacementDto> PlacementsByContainerId { get; set; } = new();
    public Guid EventId { get; set; }
    public bool IsLeadButPhaseClosed { get; set; }
}
