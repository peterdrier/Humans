using Humans.Base.Interfaces.Repositories;
using Humans.Containers.Domain;
using NodaTime;
using System.Runtime.InteropServices;

namespace Humans.Containers.Data;


internal interface IContainerRepository : IRepository
{
    Task<IReadOnlyList<Container>> GetByCampAsync(Guid campId, CancellationToken ct = default);
    Task<IReadOnlyList<Container>> GetAllAsync(CancellationToken ct = default);
    Task<Container?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Container> AddAsync(Container container, IReadOnlyCollection<ContainerImage> images, CancellationToken ct = default);
    Task<Container> UpdateAsync(Container container, IReadOnlyCollection<ContainerImage> newImages,
        IReadOnlyCollection<Guid> removeImageIds, CancellationToken ct = default);
    Task<IReadOnlyList<string>> DeleteAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<ContainerImage>> GetImagesAsync(
        IReadOnlyCollection<Guid> containerIds, CancellationToken ct = default);

    Task<ContainerPlacement?> GetPlacementAsync(Guid containerId, PlacementEventKey key, CancellationToken ct = default);

    /// <summary>Every event's placements when <paramref name="key"/> is null.</summary>
    Task<IReadOnlyList<ContainerPlacement>> GetPlacementsAsync(PlacementEventKey? key, CancellationToken ct = default);

    Task UpsertPlacementAsync(ContainerPlacement placement, CancellationToken ct = default);

    /// <summary>
    /// Keeps the notes and image on an existing row. Throws <see cref="InvalidOperationException"/> when the
    /// container is missing.
    /// </summary>
    Task<ContainerPlacement> SavePlacementGeometryAsync(
        Guid containerId, PlacementEventKey key, string geoJson, Instant now, CancellationToken ct = default);

    Task DeletePlacementAsync(Guid containerId, PlacementEventKey key, CancellationToken ct = default);
}

/// <summary>
/// An event's placements: those stamped with <see cref="EventSettingsId"/>. <see cref="Year"/> is written on create,
/// since it is still part of the primary key.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PlacementEventKey(Guid EventSettingsId, int Year);
