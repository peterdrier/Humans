using Humans.Containers;
using JetBrains.Annotations;
using Microsoft.Extensions.Localization;
using Humans.Base.Authorization;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Services;
using Humans.Containers.Contracts;
using Humans.Base.Extensions;
using Microsoft.AspNetCore.Authorization;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Humans.Users.Contracts;

namespace Humans.CityPlanning.Controllers;

[Authorize]
[Route("api/city-planning")]
[ApiController]
internal sealed class CityPlanningApiController(
    CityPlanningService cityPlanningService,
    ICampService campService,
    IContainerService containerService,
    IStringLocalizer<ContainersResource> containersLocalizer,
    IAuthorizationService authorizationService,
    IHubContext<CityPlanningHub> hubContext,
    IUserService userService,
    ILogger<CityPlanningApiController> logger) : ApiControllerBase(userService)
{
    private async Task<bool> IsMapAdminAsync() =>
        (await authorizationService.AuthorizeAsync(User, PolicyNames.CityPlanningMapAdmin)).Succeeded;

    /// <summary>Settings, all camp polygons, and unmapped seasons.</summary>
    [HttpGet("state")]
    public async Task<IActionResult> GetState([FromQuery] Guid? eventId = null)
    {
        var activeSettings = await cityPlanningService.GetSettingsAsync();
        if (activeSettings is null) return NotFound(); // no active event
        var settings = eventId is { } id
            ? await cityPlanningService.GetSettingsAsync(id)
            : activeSettings;
        if (settings is null) return NotFound();
        var campPolygons = await cityPlanningService.GetCampPolygonsAsync(settings.EventSettingsId);
        var seasonsWithout = await cityPlanningService.GetCampSeasonsWithoutCampPolygonAsync(settings.EventSettingsId);

        return Ok(new
        {
            placementState = settings.PlacementState.ToString(),
            limitZoneGeoJson = settings.LimitZoneGeoJson,
            officialZonesGeoJson = settings.OfficialZonesGeoJson,
            campPolygons,
            campSeasonsWithoutPolygon = seasonsWithout,
        });
    }

    [HttpGet("camp-polygons/{campSeasonId:guid}/history")]
    public async Task<IActionResult> GetCampPolygonHistory(Guid campSeasonId)
    {
        var history = await cityPlanningService.GetCampPolygonHistoryAsync(campSeasonId);
        var response = history
            .OrderByDescending(h => h.ModifiedAt)
            .Select(h => new
            {
                id = h.Id,
                modifiedByDisplayName = h.ModifiedByDisplayName,
                modifiedAt = h.ModifiedAt.ToDateTime(),
                areaSqm = h.AreaSqm,
                note = h.Note,
                geoJson = h.GeoJson,
            });
        return Ok(response);
    }

    /// <summary>Broadcasts the update to all connected clients.</summary>
    [HttpPut("camp-polygons/{campSeasonId:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCampPolygon(
        Guid campSeasonId,
        [FromBody] SaveCampPolygonRequest request)
    {
        var saved = await cityPlanningService.SaveCampPolygonAsync(
            campSeasonId, request.GeoJson, request.AreaSqm, note: request.Note);
        if (saved.Refusal is { } refusal)
        {
            logger.LogWarning("Rejected camp polygon for {CampSeasonId}: {Reason}", campSeasonId, refusal);
            return BadRequest();
        }

        return await BroadcastAsync(campSeasonId, saved);
    }

    /// <summary>Map admins only.</summary>
    [HttpPost("camp-polygons/{campSeasonId:guid}/restore/{historyId:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RestoreCampPolygon(
        Guid campSeasonId,
        Guid historyId)
    {
        var restored = await cityPlanningService.RestoreCampPolygonVersionAsync(campSeasonId, historyId);
        if (restored is null) return NotFound();
        if (restored.Refusal is { } refusal)
        {
            logger.LogWarning("Rejected camp polygon restore for {CampSeasonId}, history {HistoryId}: {Reason}", campSeasonId, historyId, refusal);
            return BadRequest();
        }

        return await BroadcastAsync(campSeasonId, restored);
    }

    /// <summary>A broadcast failure is logged and never fails the save that already happened.</summary>
    private async Task<IActionResult> BroadcastAsync(
        Guid campSeasonId, CampPolygonSaveResult polygon)
    {
        try
        {
            var season = await campService.GetCampSeasonByIdAsync(campSeasonId);
            var soundZoneValue = season?.SoundZone is { } sz ? (int)sz : -1;
            var campName = season?.Name ?? string.Empty;
            await hubContext.Clients.All.SendAsync(
                "CampPolygonUpdated", campSeasonId, polygon.GeoJson, polygon.AreaSqm, soundZoneValue, campName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to broadcast CampPolygonUpdated for {CampSeasonId}", campSeasonId);
        }

        return Ok(new { campSeasonId, geoJson = polygon.GeoJson, areaSqm = polygon.AreaSqm });
    }

    /// <summary>Map admins only.</summary>
    [HttpGet("export.geojson")]
    public async Task<IActionResult> ExportGeoJson([FromQuery] Guid? eventId)
    {
        if (!await IsMapAdminAsync())
        {
            return Forbid();
        }

        var geoJson = await cityPlanningService.ExportAsGeoJsonAsync(eventId);
        if (geoJson is null) return NotFound(); // no such event, or none given and none active

        return Content(geoJson, "application/geo+json");
    }

    private async Task<bool> EventExistsAsync(Guid eventId) =>
        await cityPlanningService.GetSettingsAsync(eventId) is not null;

    [HttpGet("containers/{eventId:guid}")]
    public async Task<IActionResult> GetContainers(Guid eventId)
    {
        if (!await EventExistsAsync(eventId)) return NotFound();
        var containers = await containerService.GetAllAsync();
        var placements = await containerService.GetPlacementsForEventAsync(eventId);
        var placementByContainerId = placements.ToDictionary(p => p.ContainerId, p => p);
        var camps = await campService.GetCampsForEventAsync(eventId);
        var campNameById = camps.ToDictionary(c => c.Id, c => c.Seasons.First(s => s.EventSettingsId == eventId).Name);

        var result = new List<ContainerWithPlacementApiDto>(containers.Count);
        foreach (var c in containers)
        {
            placementByContainerId.TryGetValue(c.Id, out var placement);
            // canEdit is the same Place rule the placement writes enforce.
            var canEdit = (await authorizationService.AuthorizeAsync(
                User, ContainerAuthorizationTarget.For(c, eventId), ContainerOperationRequirement.Place)).Succeeded;
            result.Add(new ContainerWithPlacementApiDto(
                c.Id,
                c.Name,
                c.Description,
                c.CampId,
                (c.CampId is { } campId ? campNameById.GetValueOrDefault(campId) : null)
                    ?? (canEdit ? c.OwnerName : null) ?? string.Empty,
                placement?.LocationGeoJson,
                placement?.PlacementNotes,
                placement?.PlacementImageUrl,
                placement?.PlacementImageFileName,
                canEdit,
                canEdit ? c.DepartmentId : null,
                canEdit ? c.RegistrationNumber : null,
                canEdit ? c.Images.MinBy(image => image.SortOrder)?.Url : null));
        }

        return Ok(result);
    }

    /// <summary>Only the containers accessible to the caller.</summary>
    [HttpGet("containers/{eventId:guid}/export.geojson")]
    public async Task<IActionResult> ExportContainersGeoJson(Guid eventId)
    {
        if (await cityPlanningService.GetSettingsAsync(eventId) is not { } settings) return NotFound();
        var geoJson = await containerService.ExportPlacementsAsGeoJsonAsync(eventId);
        if (geoJson is null) return Forbid();

        return File(System.Text.Encoding.UTF8.GetBytes(geoJson), "application/geo+json",
            $"containers-{settings.EventName}.geojson");
    }

    private async Task<bool> PlacementTargetExistsAsync(Guid id, Guid eventId) =>
        await containerService.GetByIdAsync(id) is not null && await EventExistsAsync(eventId);

    [HttpPut("containers/{id:guid}/placement/{eventId:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveContainerPlacement(
        Guid id,
        Guid eventId,
        [FromBody] SaveContainerPlacementRequest request)
    {
        if (!await PlacementTargetExistsAsync(id, eventId)) return NotFound();

        var result = await containerService.SavePlacementAsync(id, eventId, request.GeoJson);
        if (result.ErrorKey is { } key)
        {
            logger.LogWarning("Container placement refused for {ContainerId}, event {EventId}: {ErrorKey}", id, eventId, key);
            return UnprocessableEntity(containersLocalizer[key, result.ErrorArgs ?? []].Value);
        }
        var updated = result.Value!;
        return Ok(new { id = updated.ContainerId, eventId = updated.EventSettingsId, locationGeoJson = updated.LocationGeoJson });
    }

    [HttpPut("containers/{id:guid}/placement/{eventId:guid}/notes")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(11 * 1024 * 1024)] // 10 MB placement image plus multipart overhead; service enforces the image cap.
    public async Task<IActionResult> UpdateContainerPlacementNotes(
        Guid id,
        Guid eventId,
        [FromForm] UpdateContainerPlacementNotesRequest request)
    {
        if (!await PlacementTargetExistsAsync(id, eventId)) return NotFound();

        ContainerImageUpload? imageUpload = null;
        if (request.PlacementImage is { Length: > 0 } f)
        {
            imageUpload = new ContainerImageUpload(f.OpenReadStream(), f.ContentType, f.FileName, f.Length);
        }

        var result = await containerService.UpdatePlacementNotesAsync(
            id, eventId, request.PlacementNotes, imageUpload, request.RemovePlacementImage);
        if (result.ErrorKey is { } key)
        {
            logger.LogWarning("Container placement notes refused for {ContainerId}, event {EventId}: {ErrorKey}", id, eventId, key);
            return UnprocessableEntity(containersLocalizer[key, result.ErrorArgs ?? []].Value);
        }
        var updated = result.Value!;
        return Ok(new
        {
            id = updated.ContainerId,
            eventId = updated.EventSettingsId,
            placementNotes = updated.PlacementNotes,
            placementImageUrl = updated.PlacementImageUrl,
            placementImageFileName = updated.PlacementImageFileName,
        });
    }

    [HttpDelete("containers/{id:guid}/placement/{eventId:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearContainerPlacement(Guid id, Guid eventId)
    {
        if (!await PlacementTargetExistsAsync(id, eventId)) return NotFound();

        await containerService.ClearPlacementAsync(id, eventId);
        return NoContent();
    }
}

internal sealed record SaveContainerPlacementRequest(string GeoJson);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record ContainerWithPlacementApiDto(
    Guid Id,
    string Name,
    string? Description,
    Guid? CampId,
    string CampName,
    string? LocationGeoJson,
    string? PlacementNotes,
    string? PlacementImageUrl,
    string? PlacementImageFileName,
    bool CanEdit,
    Guid? DepartmentId,
    string? RegistrationNumber,
    string? PhotoUrl);

[UsedImplicitly(ImplicitUseKindFlags.Assign, ImplicitUseTargetFlags.WithMembers)]
internal sealed class UpdateContainerPlacementNotesRequest
{
    public string? PlacementNotes { get; set; }
    public IFormFile? PlacementImage { get; set; }
    public bool RemovePlacementImage { get; set; }
}
