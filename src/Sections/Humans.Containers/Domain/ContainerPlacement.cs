using NodaTime;

namespace Humans.Containers.Domain;

internal sealed class ContainerPlacement
{
    public Guid ContainerId { get; init; }
    public int Year { get; init; }

    /// <summary>
    /// The event this placement belongs to. Null only on rows from before events were tracked whose year has no
    /// event; nothing reads those. The key moves from (container, year) to (container, event) in a later PR.
    /// </summary>
    public Guid? EventSettingsId { get; set; }

    public string? LocationGeoJson { get; set; }
    public string? PlacementNotes { get; set; }
    public string? PlacementImageStoragePath { get; set; }
    public string? PlacementImageContentType { get; set; }
    public string? PlacementImageFileName { get; set; }

    public Instant CreatedAt { get; init; }
    public Instant UpdatedAt { get; set; }
}
