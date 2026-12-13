using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Containers.Contracts;

public interface IContainerService : IApplicationService
{
    Task<IReadOnlyList<ContainerDto>> GetByCampAsync(Guid campId, CancellationToken ct = default);
    Task<IReadOnlyList<ContainerDto>> GetAllAsync(CancellationToken ct = default);
    Task<ContainerDto?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<ContainerMutationResult<ContainerDto>> CreateAsync(ContainerData data, CancellationToken ct = default);
    Task<ContainerMutationResult<ContainerDto>> UpdateAsync(Guid id, ContainerData data, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);

    // The placement calls throw when the event does not exist: callers resolve it first.
    Task<IReadOnlyList<ContainerPlacementDto>> GetPlacementsForEventAsync(Guid eventSettingsId, CancellationToken ct = default);
    Task<ContainerMutationResult<ContainerPlacementDto>> SavePlacementAsync(Guid containerId, Guid eventSettingsId, string geoJson, CancellationToken ct = default);
    Task ClearPlacementAsync(Guid containerId, Guid eventSettingsId, CancellationToken ct = default);

    /// <summary>Returns a refusal key when the container has no placement row for the event.</summary>
    Task<ContainerMutationResult<ContainerPlacementDto>> UpdatePlacementNotesAsync(
        Guid containerId,
        Guid eventSettingsId,
        string? notes,
        ContainerImageUpload? image,
        bool removeImage,
        CancellationToken ct = default);

    /// <summary>
    /// The event's placed containers as a GeoJSON FeatureCollection: every camp's for Camps Admin, Admin and the
    /// city-planning team, otherwise the camps the caller leads; null when they lead none. Never phase-gated.
    /// </summary>
    Task<string?> ExportPlacementsAsGeoJsonAsync(Guid eventSettingsId, CancellationToken ct = default);

    /// <summary>Includes every camp with a season in the event, even one with no containers.</summary>
    Task<IReadOnlyList<ContainerCampGroup>> GetAdminOverviewAsync(Guid eventSettingsId, CancellationToken ct = default);

}

public record ContainerCampGroup(
    Guid CampId,
    string CampName,
    IReadOnlyList<ContainerWithPlacement> Containers);

public record ContainerWithPlacement(ContainerDto Container, ContainerPlacementDto? Placement);

public record ContainerImageUpload(Stream Content, string ContentType, string FileName, long Length);

/// <summary>
/// <see cref="Id"/> is <see cref="Guid.Empty"/> for the legacy single image held in the <c>containers</c> columns.
/// </summary>
public record ContainerImageDto(Guid Id, string Url, string? FileName)
{
    public int SortOrder { get; init; }
}

public record ContainerDto(
    Guid Id,
    Guid? CampId,
    string Name,
    string? Description,
    IReadOnlyList<ContainerImageDto> Images)
{
    public Guid? DepartmentId { get; init; }
    public string? RegistrationNumber { get; init; }
    public string? OwnerName { get; init; }
}

public record ContainerPlacementDto(
    Guid ContainerId,
    Guid EventSettingsId,
    string? LocationGeoJson,
    string? PlacementNotes,
    string? PlacementImageUrl,
    string? PlacementImageFileName,
    Instant UpdatedAt
)
{
    public bool IsPlaced => LocationGeoJson is not null;
    public bool HasPlacementInfo => !string.IsNullOrEmpty(PlacementNotes) || PlacementImageUrl is not null;
}

public record ContainerData(
    Guid? CampId,
    string Name,
    string? Description,
    IReadOnlyList<ContainerImageUpload>? NewImages = null,
    IReadOnlyList<Guid>? RemoveImageIds = null
)
{
    // Camp and map forms never carry an inventory edit, even when submitted by an admin.
    internal InventoryEdit? Inventory { get; init; }
}

internal sealed record InventoryEdit(Guid? DepartmentId, string? RegistrationNumber);

/// <summary>Successful owner DTO or a refusal key and arguments for caller localization.</summary>
public sealed record ContainerMutationResult<T>(T? Value, string? ErrorKey = null, object[]? ErrorArgs = null)
    where T : class
{
    internal string? ErrorField { get; init; }
}
