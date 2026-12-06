using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Containers.Contracts;

public interface IContainerService : IApplicationService
{
    Task<IReadOnlyList<ContainerDto>> GetByCampAsync(Guid campId, CancellationToken ct = default);
    Task<IReadOnlyList<ContainerDto>> GetAllAsync(CancellationToken ct = default);
    Task<ContainerDto?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<ContainerMutationResult<ContainerDto>> CreateAsync(ContainerData data, Guid actorUserId, CancellationToken ct = default);
    Task<ContainerMutationResult<ContainerDto>> UpdateAsync(Guid id, ContainerData data, Guid actorUserId, CancellationToken ct = default);
    Task DeleteAsync(Guid id, Guid actorUserId, CancellationToken ct = default);

    // The placement calls throw when the event does not exist: callers resolve it first.
    Task<IReadOnlyList<ContainerPlacementDto>> GetPlacementsForEventAsync(Guid eventSettingsId, CancellationToken ct = default);
    Task<ContainerMutationResult<ContainerPlacementDto>> SavePlacementAsync(Guid containerId, Guid eventSettingsId, string geoJson, Guid actorUserId, CancellationToken ct = default);
    Task ClearPlacementAsync(Guid containerId, Guid eventSettingsId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Returns a refusal key when the container has no placement row for the event.</summary>
    Task<ContainerMutationResult<ContainerPlacementDto>> UpdatePlacementNotesAsync(
        Guid containerId,
        Guid eventSettingsId,
        string? notes,
        ContainerImageUpload? image,
        bool removeImage,
        Guid actorUserId,
        CancellationToken ct = default);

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
    Guid CampId,
    string Name,
    string? Description,
    IReadOnlyList<ContainerImageDto> Images);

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
    Guid CampId,
    string Name,
    string? Description,
    IReadOnlyList<ContainerImageUpload>? NewImages = null,
    IReadOnlyList<Guid>? RemoveImageIds = null
);

/// <summary>Successful owner DTO or a refusal key and arguments for caller localization.</summary>
public sealed record ContainerMutationResult<T>(T? Value, string? ErrorKey = null, object[]? ErrorArgs = null)
    where T : class;
