using NodaTime;

namespace Humans.Containers.Domain;

internal sealed class ContainerPlacement
{
    public Guid ContainerId { get; init; }
    public int Year { get; init; }

    /// <summary>
    /// The event this placement belongs to. Null on rows from before events were tracked, until the
    /// <c>containers.event-ids</c> data migration stamps them; until then they belong to the earliest event of their
    /// year. The key moves from (container, year) to (container, event) once every row is stamped.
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
