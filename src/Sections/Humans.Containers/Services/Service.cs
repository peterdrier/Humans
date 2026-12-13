using System.Text.Json;
using Humans.Base.Interfaces;
using Humans.Audit.Contracts;
using Humans.Camps.Contracts;
using Humans.Containers.Contracts;
using Humans.Containers.Data;
using Humans.Containers.Domain;
using Humans.Settings.Contracts;
using Humans.Teams.Contracts;
using NodaTime;

namespace Humans.Containers.Services;

internal sealed class Service(
    IContainerRepository repo,
    IFileStorage fileStorage,
    ICampService campService,
    ITeamService teams,
    ISettingsService settingsService,
    IAuditLogService auditLog,
    IClock clock,
    ContainersCaller caller,
    ILogger<Service> logger) : IContainerService
{
    // Names travel into JS string templates and HTML on the map pages; ban the characters
    // that are ever token-significant there rather than trusting every sink to escape.
    private static readonly char[] InvalidNameChars = ['<', '>', '$'];

    private static readonly HashSet<string> AllowedContentTypes =
        new(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/png", "image/webp" };
    private static readonly HashSet<string> AllowedImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };
    private const long MaxImageBytes = 10 * 1024 * 1024;
    private const int MaxImagesPerContainer = 5;
    private const int MaxImageFileNameLength = 256;
    private const int MaxPlacementNotesLength = 5000;

    public async Task<ContainerMutationResult<ContainerDto>> CreateAsync(ContainerData data, CancellationToken ct = default)
    {
        var actorUserId = await caller.RequireAsync(data.Inventory is null ? data.CampId : null, null, ContainerOperation.Manage, ct);
        if (ValidateName(data.Name) is { } nameError) return nameError.ToResult<ContainerDto>();

        var uploads = data.NewImages ?? [];
        foreach (var upload in uploads)
        {
            if (ValidateImage(upload) is { } imageError) return imageError.ToResult<ContainerDto>();
        }
        if (ValidateImageCount(uploads.Count) is { } countError) return countError.ToResult<ContainerDto>();

        var now = clock.GetCurrentInstant();
        var id = Guid.NewGuid();
        var container = new Container
        {
            Id = id,
            Name = data.Name,
            Description = data.Description,
            CreatedAt = now,
            UpdatedAt = now
        };

        if (await SetInventoryAsync(container, data, ct) is { } refusal) return refusal.ToResult<ContainerDto>();

        var images = await SaveImagesAsync(id, uploads, firstSortOrder: 0, now, ct);
        Container created;
        try
        {
            created = await repo.AddAsync(container, images, ct);
        }
        catch
        {
            await DeleteUnlinkedGalleryImagesAsync(id, images);
            throw;
        }

        await auditLog.LogAsync(
            ContainersAuditActions.ContainerCreated, ContainersAuditSubjectTypes.Container, created.Id,
            $"Created container '{created.Name}' ({InventoryLabel(created)})",
            actorUserId,
            targetId: created.CampId ?? created.DepartmentId, targetType: OwnerType(created));
        return new((await ToDtosAsync([created], CancellationToken.None)).Single());
    }

    public async Task<ContainerMutationResult<ContainerDto>> UpdateAsync(Guid id, ContainerData data, CancellationToken ct = default)
    {
        if (ValidateName(data.Name) is { } nameError) return nameError.ToResult<ContainerDto>();

        var uploads = data.NewImages ?? [];
        foreach (var upload in uploads)
        {
            if (ValidateImage(upload) is { } imageError) return imageError.ToResult<ContainerDto>();
        }

        var container = await repo.GetByIdAsync(id, ct)
            ?? throw new InvalidOperationException("Container not found.");
        var actorUserId = await caller.RequireAsync(data.Inventory is null ? container.CampId : null, null, ContainerOperation.Manage, ct);
        var before = InventoryLabel(container);
        if (data.Inventory is not null && await SetInventoryAsync(container, data, ct) is { } refusal)
            return refusal.ToResult<ContainerDto>();

        var now = clock.GetCurrentInstant();
        var removeIds = data.RemoveImageIds ?? [];
        var existing = await repo.GetImagesAsync([id], ct);
        var removed = existing.Where(i => removeIds.Contains(i.Id)).ToList();
        var removeLegacy = container.ImageStoragePath is not null && removeIds.Contains(Guid.Empty);

        var keptCount = existing.Count - removed.Count
            + (container.ImageStoragePath is not null && !removeLegacy ? 1 : 0);
        if (ValidateImageCount(keptCount + uploads.Count) is { } countError) return countError.ToResult<ContainerDto>();

        container.Name = data.Name;
        container.Description = data.Description;
        container.UpdatedAt = now;

        var obsoletePaths = removed.Select(i => i.StoragePath).ToList();
        if (removeLegacy)
        {
            obsoletePaths.Add(container.ImageStoragePath!);
            container.ImageStoragePath = null;
            container.ImageContentType = null;
            container.ImageFileName = null;
        }

        var nextSortOrder = existing.Except(removed).Select(i => i.SortOrder + 1).DefaultIfEmpty(0).Max();
        var images = await SaveImagesAsync(id, uploads, nextSortOrder, now, ct);

        try
        {
            var updated = await repo.UpdateAsync(container, images, removed.Select(i => i.Id).ToList(), ct);
            var after = InventoryLabel(updated);
            var change = string.Equals(before, after, StringComparison.Ordinal) ? "" : $" ({before} → {after})";
            await auditLog.LogAsync(
                ContainersAuditActions.ContainerUpdated, ContainersAuditSubjectTypes.Container, updated.Id,
                $"Updated container '{updated.Name}'{change}",
                actorUserId,
                targetId: updated.CampId ?? updated.DepartmentId, targetType: OwnerType(updated));
            return new((await ToDtosAsync([updated], CancellationToken.None)).Single());
        }
        finally
        {
            await DeleteUnlinkedGalleryImagesAsync(id, images, obsoletePaths);
        }
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var container = await repo.GetByIdAsync(id, ct)
            ?? throw new InvalidOperationException("Container not found.");
        var actorUserId = await caller.RequireAsync(container.CampId, null, ContainerOperation.Manage, ct);
        var candidates = (await repo.GetImagesAsync([id], ct)).Select(image => image.StoragePath)
            .Concat((await repo.GetPlacementsAsync(null, ct)).Where(p => p.ContainerId == id)
                .Select(p => p.PlacementImageStoragePath).OfType<string>()).ToList();
        if (container.ImageStoragePath is { } legacyPath) candidates.Add(legacyPath);

        IReadOnlyList<string>? deletedPaths = null;
        try
        {
            deletedPaths = await repo.DeleteAsync(id, ct);
            await auditLog.LogAsync(
                ContainersAuditActions.ContainerDeleted, ContainersAuditSubjectTypes.Container, container.Id,
                $"Deleted container '{container.Name}'",
                actorUserId,
                targetId: container.CampId ?? container.DepartmentId, targetType: OwnerType(container));
        }
        finally
        {
            try
            {
                if (await repo.GetByIdAsync(id, CancellationToken.None) is null)
                    await DeleteFilesAsync(deletedPaths ?? candidates, id, "its deletion");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not verify container {ContainerId} deletion; retaining image files", id);
            }
        }
    }

    // Best effort: request cancellation must not strand files, and a failure is logged, not thrown.
    private async Task DeleteFilesAsync(IEnumerable<string> paths, Guid containerId, string reason, string? eventName = null)
    {
        foreach (var path in paths.Distinct(StringComparer.Ordinal))
        {
            try
            {
                await fileStorage.DeleteAsync(path, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to delete image file {StoragePath} of container {ContainerId} after {Reason}, event {EventName}",
                    path, containerId, reason, eventName);
            }
        }
    }

    private async Task DeleteUnlinkedGalleryImagesAsync(
        Guid containerId, IReadOnlyCollection<ContainerImage> images, IReadOnlyCollection<string>? obsoletePaths = null)
    {
        var candidates = images.Select(image => image.StoragePath).Concat(obsoletePaths ?? []).ToList();
        if (candidates.Count == 0) return;
        try
        {
            // A failed acknowledgement may follow a committed save. Confirm references first.
            var current = await repo.GetByIdAsync(containerId, CancellationToken.None);
            var linked = (await repo.GetImagesAsync([containerId], CancellationToken.None))
                .Select(image => image.StoragePath).ToHashSet(StringComparer.Ordinal);
            if (current?.ImageStoragePath is { } legacyPath) linked.Add(legacyPath);
            await DeleteFilesAsync(candidates.Where(path => !linked.Contains(path)), containerId, "a metadata write");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not verify image references for container {ContainerId}; retaining files", containerId);
        }
    }

    public async Task<ContainerMutationResult<ContainerPlacementDto>> SavePlacementAsync(
        Guid containerId, Guid eventSettingsId, string geoJson, CancellationToken ct = default)
    {
        var actorUserId = await RequirePlacerAsync(containerId, eventSettingsId, ct);
        if (!IsValidContainerPlacementGeoJson(geoJson))
            return new(null, "Containers_Error_InvalidPlacementGeoJson");

        var (evt, key) = await ResolveEventAsync(eventSettingsId, ct);
        var placement = await repo.SavePlacementGeometryAsync(
            containerId, key, geoJson, clock.GetCurrentInstant(), ct);
        await auditLog.LogAsync(
            ContainersAuditActions.ContainerPlacementSaved, ContainersAuditSubjectTypes.ContainerPlacement, containerId,
            $"Placed container on map for {evt.EventName}",
            actorUserId,
            targetId: containerId, targetType: ContainersAuditSubjectTypes.Container);
        return new(ToPlacementDto(placement, eventSettingsId));
    }

    private async Task<Guid> RequirePlacerAsync(Guid containerId, Guid eventSettingsId, CancellationToken ct)
    {
        var container = await repo.GetByIdAsync(containerId, ct)
            ?? throw new InvalidOperationException("Container not found.");
        return await caller.RequireAsync(container.CampId, eventSettingsId, ContainerOperation.Place, ct);
    }

    private static bool IsValidContainerPlacementGeoJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!string.Equals(root.GetProperty("type").GetString(), "Feature", StringComparison.Ordinal)) return false;
            var geometry = root.GetProperty("geometry");
            if (!string.Equals(geometry.GetProperty("type").GetString(), "Polygon", StringComparison.Ordinal)) return false;
            var properties = root.GetProperty("properties");
            if (!IsFiniteNumber(properties.GetProperty("center_lng"))
                || !IsFiniteNumber(properties.GetProperty("center_lat"))
                || !IsFiniteNumber(properties.GetProperty("rotation_degrees"))) return false;
            if (properties.GetProperty("center_lng").GetDouble() is < -180 or > 180
                || properties.GetProperty("center_lat").GetDouble() is < -90 or > 90) return false;

            var coordinates = geometry.GetProperty("coordinates");
            if (coordinates.GetArrayLength() == 0) return false;
            foreach (var ring in coordinates.EnumerateArray())
            {
                if (ring.GetArrayLength() < 4) return false;
                foreach (var position in ring.EnumerateArray())
                {
                    if (position.GetArrayLength() < 2 || position.EnumerateArray().Any(n => !IsFiniteNumber(n))) return false;
                    if (position[0].GetDouble() is < -180 or > 180 || position[1].GetDouble() is < -90 or > 90) return false;
                }
                if (!ring[0].EnumerateArray().Select(n => n.GetDouble())
                    .SequenceEqual(ring[ring.GetArrayLength() - 1].EnumerateArray().Select(n => n.GetDouble()))) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }

        static bool IsFiniteNumber(JsonElement value) =>
            value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number);
    }

    public async Task ClearPlacementAsync(Guid containerId, Guid eventSettingsId, CancellationToken ct = default)
    {
        var actorUserId = await RequirePlacerAsync(containerId, eventSettingsId, ct);
        var (evt, key) = await ResolveEventAsync(eventSettingsId, ct);
        var existing = await repo.GetPlacementAsync(containerId, key, ct);
        if (existing is null) return;

        var hasMetadata = !string.IsNullOrEmpty(existing.PlacementNotes)
            || existing.PlacementImageStoragePath is not null;

        if (!hasMetadata)
        {
            await repo.DeletePlacementAsync(containerId, key, ct);
        }
        else
        {
            existing.EventSettingsId = eventSettingsId;
            existing.LocationGeoJson = null;
            existing.UpdatedAt = clock.GetCurrentInstant();
            await repo.UpsertPlacementAsync(existing, ct);
        }

        await auditLog.LogAsync(
            ContainersAuditActions.ContainerPlacementCleared, ContainersAuditSubjectTypes.ContainerPlacement, containerId,
            $"Cleared container placement for {evt.EventName}",
            actorUserId,
            targetId: containerId, targetType: ContainersAuditSubjectTypes.Container);
    }

    public async Task<ContainerMutationResult<ContainerPlacementDto>> UpdatePlacementNotesAsync(
        Guid containerId,
        Guid eventSettingsId,
        string? notes,
        ContainerImageUpload? image,
        bool removeImage,
        CancellationToken ct = default)
    {
        var actorUserId = await RequirePlacerAsync(containerId, eventSettingsId, ct);
        if (notes is { Length: > MaxPlacementNotesLength } && !string.IsNullOrWhiteSpace(notes))
            return new(null, "Containers_Error_PlacementNotesLength", [MaxPlacementNotesLength]);

        if (ValidateImage(image) is { } imageError) return imageError.ToResult<ContainerPlacementDto>();

        var (evt, key) = await ResolveEventAsync(eventSettingsId, ct);
        var placement = await repo.GetPlacementAsync(containerId, key, ct);
        if (placement is null) return new(null, "Containers_Error_PlacementNotFound");

        placement.EventSettingsId = eventSettingsId;
        placement.PlacementNotes = string.IsNullOrWhiteSpace(notes) ? null : notes;

        var previousImagePath = placement.PlacementImageStoragePath;
        string? newImagePath = null;
        if (removeImage && previousImagePath is not null)
        {
            placement.PlacementImageStoragePath = null;
            placement.PlacementImageContentType = null;
            placement.PlacementImageFileName = null;
        }
        else if (image is not null)
        {
            newImagePath = await SaveImageAsync(containerId, image, ct);
            placement.PlacementImageStoragePath = newImagePath;
            placement.PlacementImageContentType = image.ContentType;
            placement.PlacementImageFileName = DisplayFileName(image.FileName);
        }

        placement.UpdatedAt = clock.GetCurrentInstant();
        try
        {
            await repo.UpsertPlacementAsync(placement, ct);
            await auditLog.LogAsync(
                ContainersAuditActions.ContainerPlacementNotesUpdated, ContainersAuditSubjectTypes.ContainerPlacement, containerId,
                $"Updated placement notes for {evt.EventName}",
                actorUserId,
                targetId: containerId, targetType: ContainersAuditSubjectTypes.Container);
            return new(ToPlacementDto(placement, eventSettingsId));
        }
        finally
        {
            if (newImagePath is not null || (removeImage && previousImagePath is not null))
            {
                try
                {
                    var linked = await repo.GetPlacementAsync(containerId, key, CancellationToken.None);
                    var candidates = new[] { previousImagePath, newImagePath }.OfType<string>();
                    await DeleteFilesAsync(candidates.Where(path => !string.Equals(
                        path, linked?.PlacementImageStoragePath, StringComparison.Ordinal)),
                        containerId, "a placement image change", evt.EventName);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "Could not verify placement image reference for container {ContainerId}, event {EventName}; retaining files",
                        containerId, evt.EventName);
                }
            }
        }
    }

    private static string OwnerType(Container container) => container.CampId is null
        ? ContainersAuditSubjectTypes.Team : ContainersAuditSubjectTypes.Camp;

    private static string InventoryLabel(Container c) =>
        $"{c.RegistrationNumber ?? "unnumbered"}, {OwnerType(c)} {c.CampId ?? c.DepartmentId}";

    private async Task<ValidationError?> SetInventoryAsync(Container container, ContainerData data, CancellationToken ct)
    {
        var departmentId = data.Inventory?.DepartmentId;
        if (data.CampId.HasValue == departmentId.HasValue)
            return new("Choose one camp or department.");
        if (data.CampId is { } campId && await campService.GetCampByIdAsync(campId, ct) is null)
            return new("Containers_Error_CampNotFound");
        if (departmentId is { } id && departmentId != container.DepartmentId
            && await teams.GetTeamAsync(id, ct) is not { IsActive: true, IsSystemTeam: false, ParentTeamId: null })
            return new("Choose an active department.");

        var number = data.Inventory?.RegistrationNumber?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(number)) number = null;
        if (number is not null)
        {
            if (number.Length > 32 || !number.All(char.IsAsciiLetterOrDigit))
                return new("Use up to 32 letters and digits, for example BB73.") { Field = nameof(ContainerDto.RegistrationNumber) };
            if ((await repo.GetAllAsync(ct)).Any(c => c.Id != container.Id &&
                string.Equals(c.RegistrationNumber, number, StringComparison.OrdinalIgnoreCase)))
                return new("Another container already has that registration number.") { Field = nameof(ContainerDto.RegistrationNumber) };
        }

        container.CampId = data.CampId;
        container.DepartmentId = departmentId;
        container.RegistrationNumber = number;
        return null;
    }

    private static ValidationError? ValidateName(string name) => name.IndexOfAny(InvalidNameChars) >= 0
        ? new("Containers_Error_InvalidName") { Field = nameof(ContainerDto.Name) } : null;

    private static ValidationError? ValidateImageCount(int total) => total > MaxImagesPerContainer
        ? new("Containers_Error_TooManyImages", MaxImagesPerContainer) { Field = nameof(ContainerDto.Images) } : null;

    private static ValidationError? ValidateImage(ContainerImageUpload? image)
    {
        if (image is null) return null;
        if (!AllowedContentTypes.Contains(image.ContentType))
            return new("Containers_Error_ImageType") { Field = nameof(ContainerDto.Images) };
        if (image.Length > MaxImageBytes)
            return new("Containers_Error_ImageTooLarge") { Field = nameof(ContainerDto.Images) };
        var fileName = DisplayFileName(image.FileName);
        if (fileName.Length > MaxImageFileNameLength)
            return new("Containers_Error_ImageFileNameLength", MaxImageFileNameLength) { Field = nameof(ContainerDto.Images) };
        // Security: extension whitelist prevents image/jpeg + .html from being served as HTML.
        return !AllowedImageExtensions.Contains(Path.GetExtension(fileName))
            ? new("Containers_Error_ImageExtension") { Field = nameof(ContainerDto.Images) } : null;
    }

    private sealed record ValidationError(string Key, params object[] Args)
    {
        public string? Field { get; init; }

        public ContainerMutationResult<T> ToResult<T>() where T : class => new(null, Key, Args) { ErrorField = Field };
    }

    private async Task<string> SaveImageAsync(Guid containerId, ContainerImageUpload image, CancellationToken ct)
    {
        var ext = Path.GetExtension(DisplayFileName(image.FileName));
        var key = $"uploads/containers/{containerId}/{Guid.NewGuid()}{ext}";
        await fileStorage.SaveAsync(key, image.Content, ct);
        return key;
    }

    private async Task<IReadOnlyCollection<ContainerImage>> SaveImagesAsync(
        Guid containerId,
        IReadOnlyList<ContainerImageUpload> uploads,
        int firstSortOrder,
        Instant now,
        CancellationToken ct)
    {
        if (uploads.Count == 0) return [];

        var rows = new List<ContainerImage>(uploads.Count);
        try
        {
            for (var i = 0; i < uploads.Count; i++)
            {
                var upload = uploads[i];
                rows.Add(new ContainerImage
                {
                    Id = Guid.NewGuid(),
                    ContainerId = containerId,
                    StoragePath = await SaveImageAsync(containerId, upload, ct),
                    ContentType = upload.ContentType,
                    FileName = DisplayFileName(upload.FileName),
                    SortOrder = firstSortOrder + i,
                    CreatedAt = now,
                });
            }
        }
        catch
        {
            // No database write has started; only these new files belong to the failed batch.
            await DeleteFilesAsync(rows.Select(row => row.StoragePath), containerId, "a failed upload");
            throw;
        }
        return rows;
    }

    private static string DisplayFileName(string fileName) =>
        fileName.Split('/', '\\').Last();

    public async Task<IReadOnlyList<ContainerDto>> GetByCampAsync(Guid campId, CancellationToken ct = default)
    {
        var containers = await repo.GetByCampAsync(campId, ct);
        return await ToDtosAsync(containers, ct);
    }

    public async Task<IReadOnlyList<ContainerDto>> GetAllAsync(CancellationToken ct = default)
    {
        var containers = await repo.GetAllAsync(ct);
        return await ToDtosAsync(containers, ct);
    }

    internal async Task<IReadOnlyList<InventoryOwner>> GetOwnersAsync(ContainerDto? current, CancellationToken ct = default)
    {
        await caller.RequireAsync(null, null, ContainerOperation.Manage, ct);
        var camps = new Dictionary<Guid, CampInfo>();
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        foreach (var year in events.Select(e => e.Year).Distinct().OrderDescending())
            foreach (var camp in await campService.GetCampsForYearAsync(year, ct))
                camps.TryAdd(camp.Id, camp);
        if (current?.CampId is { } campId && !camps.ContainsKey(campId)
            && await campService.GetCampByIdAsync(campId, ct) is { } owner)
            camps.Add(campId, owner);

        var departments = (await teams.GetTeamsAsync(ct)).Values
            .Where(t => t.Id == current?.DepartmentId || (t.IsActive && !t.IsSystemTeam && t.ParentTeamId is null));
        return [
            .. camps.Values.Select(c => new InventoryOwner(c.Id, false, c.Active?.Name ?? c.Slug, c.Slug)),
            .. departments.Select(t => new InventoryOwner(t.Id, true, t.Name, t.Slug))
        ];
    }

    public async Task<ContainerDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var container = await repo.GetByIdAsync(id, ct);
        if (container is null) return null;
        return (await ToDtosAsync([container], ct)).Single();
    }

    public async Task<IReadOnlyList<ContainerPlacementDto>> GetPlacementsForEventAsync(
        Guid eventSettingsId, CancellationToken ct = default)
    {
        var (_, key) = await ResolveEventAsync(eventSettingsId, ct);
        var placements = await repo.GetPlacementsAsync(key, ct);
        return placements.Select(p => ToPlacementDto(p, eventSettingsId)).ToList();
    }

    public async Task<string?> ExportPlacementsAsGeoJsonAsync(Guid eventSettingsId, CancellationToken ct = default)
    {
        var seesEveryCamp = await caller.SeesEveryCampAsync(ct);
        var leadCampIds = seesEveryCamp ? null : await caller.GetLeadCampIdsAsync(eventSettingsId, ct);
        if (leadCampIds is { Count: 0 }) return null;

        var containersById = (await GetAllAsync(ct)).ToDictionary(c => c.Id, c => c);
        var features = (await GetPlacementsForEventAsync(eventSettingsId, ct))
            .Where(p => p.LocationGeoJson is not null)
            .Where(p => containersById.ContainsKey(p.ContainerId))
            .Select(p => (Placement: p, Container: containersById[p.ContainerId]))
            .Where(t => leadCampIds is null || t.Container.CampId is { } campId && leadCampIds.Contains(campId))
            .Select(t =>
            {
                var f = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(t.Placement.LocationGeoJson!);
                var props = f?["properties"]?.AsObject();
                if (props != null)
                {
                    props["containerId"] = t.Container.Id.ToString();
                    props["containerName"] = t.Container.Name;
                    props["type"] = "Container";
                }
                return (System.Text.Json.Nodes.JsonNode?)f;
            });

        var collection = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "FeatureCollection",
            ["features"] = new System.Text.Json.Nodes.JsonArray(features.ToArray()),
        };

        return collection.ToJsonString();
    }

    public async Task<IReadOnlyList<ContainerCampGroup>> GetAdminOverviewAsync(
        Guid eventSettingsId, CancellationToken ct = default)
    {
        var (_, key) = await ResolveEventAsync(eventSettingsId, ct);
        var allContainers = await GetAllAsync(ct);
        var placements = await repo.GetPlacementsAsync(key, ct);
        var placementByContainerId = placements.ToDictionary(p => p.ContainerId, p => p);
        var camps = await campService.GetCampsForEventAsync(eventSettingsId, ct);

        ContainerWithPlacement Compose(ContainerDto c) => new(
            c,
            placementByContainerId.TryGetValue(c.Id, out var p) ? ToPlacementDto(p, eventSettingsId) : null);

        var byCampId = allContainers
            .Where(c => c.CampId.HasValue)
            .GroupBy(c => c.CampId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        return camps
            .Select(camp => new ContainerCampGroup(
                camp.Id,
                camp.Seasons.First(s => s.EventSettingsId == eventSettingsId).Name,
                byCampId.TryGetValue(camp.Id, out var cs)
                    ? cs.Select(Compose).ToList()
                    : []))
            .ToList();
    }

    private async Task<IReadOnlyList<ContainerDto>> ToDtosAsync(
        IReadOnlyList<Container> containers, CancellationToken ct)
    {
        var imagesByContainerId = await LoadImagesAsync(containers, ct);
        var names = new Dictionary<Guid, string?>();
        foreach (var campId in containers.Select(c => c.CampId).OfType<Guid>().Distinct())
        {
            var camp = await campService.GetCampByIdAsync(campId, ct);
            names[campId] = camp?.Active?.Name ?? camp?.Slug;
        }
        var departments = containers.Select(c => c.DepartmentId).OfType<Guid>().Distinct().ToList();
        if (departments.Count > 0)
            foreach (var team in (await teams.GetTeamsWithParentsAsync(departments, ct)).Values)
                names[team.Id] = team.Name;

        return containers.Select(c => ToDto(c, imagesByContainerId.GetValueOrDefault(c.Id, [])) with
        {
            OwnerName = (c.CampId ?? c.DepartmentId) is { } id ? names.GetValueOrDefault(id) : null,
        }).ToList();
    }

    private async Task<Dictionary<Guid, List<ContainerImage>>> LoadImagesAsync(
        IReadOnlyList<Container> containers, CancellationToken ct)
    {
        var images = await repo.GetImagesAsync(containers.Select(c => c.Id).ToList(), ct);
        return images
            .GroupBy(i => i.ContainerId)
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    internal static ContainerDto ToDto(Container c, IReadOnlyList<ContainerImage> images)
    {
        var gallery = new List<ContainerImageDto>(images.Count + 1);
        // Legacy containers still hold their single image in the containers columns;
        // Guid.Empty addresses it so callers see one uniform, removable gallery.
        if (c.ImageStoragePath is not null)
        {
            gallery.Add(new ContainerImageDto(Guid.Empty, $"/{c.ImageStoragePath}", c.ImageFileName)
            { SortOrder = int.MinValue });
        }
        gallery.AddRange(images
            .Select(i => new ContainerImageDto(i.Id, $"/{i.StoragePath}", i.FileName) { SortOrder = i.SortOrder }));

        return new ContainerDto(c.Id, c.CampId, c.Name, c.Description, gallery)
        {
            RegistrationNumber = c.RegistrationNumber,
            DepartmentId = c.DepartmentId,
        };
    }

    /// <summary>
    /// Throws when the event does not exist: callers pass an event they already resolved. Unstamped placements of the
    /// event's year belong to it when it is the earliest event of that year.
    /// </summary>
    private async Task<(EventSettingsInfo Event, PlacementEventKey Key)> ResolveEventAsync(
        Guid eventSettingsId, CancellationToken ct)
    {
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        var evt = events.FirstOrDefault(e => e.Id == eventSettingsId)
            ?? throw new InvalidOperationException($"Event {eventSettingsId} does not exist.");
        var owner = PickEventForYear(events, evt.Year);
        return (evt, new PlacementEventKey(evt.Id, evt.Year, owner?.Id == evt.Id));
    }

    /// <summary>
    /// The event an unstamped placement of <paramref name="year"/> belongs to: the earliest of that year by gate
    /// opening, deleted ones aside. Null when the year has no event; such rows stay unstamped.
    /// </summary>
    internal static EventSettingsInfo? PickEventForYear(IReadOnlyList<EventSettingsInfo> events, int year) =>
        events
            .Where(e => e.Year == year && e.Status != EventSettingsStatus.Deleted)
            .OrderBy(e => e.GateOpeningDate)
            .FirstOrDefault();

    /// <summary>Unstamped placements and the event each will get; those of a year with no event are left out.</summary>
    internal async Task<IReadOnlyList<(Guid ContainerId, int Year, EventSettingsInfo Event)>> GetEventIdPlanAsync(
        CancellationToken ct = default)
    {
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        return [.. (await repo.GetUnstampedPlacementsAsync(ct))
            .Select(r => (r.ContainerId, r.Year, Event: PickEventForYear(events, r.Year)))
            .Where(r => r.Event is not null)
            .Select(r => (r.ContainerId, r.Year, r.Event!))];
    }

    internal async Task<int> StampEventIdsAsync(CancellationToken ct = default)
    {
        var eventByYear = (await GetEventIdPlanAsync(ct))
            .Select(p => (p.Year, p.Event.Id))
            .Distinct()
            .ToDictionary(p => p.Year, p => p.Id);
        return await repo.StampEventIdsAsync(eventByYear, ct);
    }

    internal static ContainerPlacementDto ToPlacementDto(ContainerPlacement p, Guid eventSettingsId) => new(
        p.ContainerId,
        eventSettingsId,
        p.LocationGeoJson,
        p.PlacementNotes,
        p.PlacementImageStoragePath is not null ? $"/{p.PlacementImageStoragePath}" : null,
        p.PlacementImageFileName,
        p.UpdatedAt);
}

internal sealed record InventoryOwner(Guid Id, bool IsDepartment, string Name, string Slug);
