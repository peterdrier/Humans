using Humans.Containers;
using Microsoft.Extensions.Localization;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Services;
using Humans.Containers.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.CityPlanning.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;

namespace Humans.CityPlanning.Controllers;

[Authorize]
[Route("CityPlanning")]
internal sealed class CityPlanningController(
    CityPlanningService cityPlanningService,
    IContainerService containerService,
    IStringLocalizer<ContainersResource> containersLocalizer,
    IUserService userService,
    IAuthorizationService authorizationService,
    ILogger<CityPlanningController> logger) : HumansControllerBase(userService)
{
    private async Task<bool> IsMapAdminAsync() =>
        (await authorizationService.AuthorizeAsync(User, PolicyNames.CityPlanningMapAdmin)).Succeeded;

    private async Task<(IActionResult? Error, UserInfo? User)> RequireMapAdminAsync()
    {
        var (userError, user) = await RequireCurrentUserAsync();
        if (userError is not null) return (userError, null);
        if (!await IsMapAdminAsync()) return (Forbid(), null);
        return (null, user);
    }

    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var (error, user) = await RequireCurrentUserAsync();
        if (error != null) return error;

        var settings = await cityPlanningService.GetSettingsAsync();
        if (settings is null) return NotFound(); // no active event
        var isMapAdmin = await IsMapAdminAsync();
        var leadCamps = await cityPlanningService.GetLeadCampsAsync(user.Id, settings.Year);

        return View(new CityPlanningIndexViewModel
        {
            Year = settings.Year,
            IsMapAdmin = isMapAdmin,
            IsBarrioLead = leadCamps.Count > 0,
            PlacementState = settings.PlacementState,
            IsContainerPlacementOpen = settings.IsContainerPlacementOpen,
        });
    }

    [HttpGet("BarrioMap")]
    public async Task<IActionResult> BarrioMap()
    {
        var (error, user) = await RequireCurrentUserAsync();
        if (error != null) return error;

        var settings = await cityPlanningService.GetSettingsAsync();
        if (settings is null) return NotFound(); // no active event
        var isMapAdmin = await IsMapAdminAsync();
        var leadCamps = await cityPlanningService.GetLeadCampsAsync(user.Id, settings.Year);
        var userSeasonId = leadCamps.FirstOrDefault()?.GetLeadSeasonIdForYear(user.Id, settings.Year);
        var seasonsWithout = await cityPlanningService.GetCampSeasonsWithoutCampPolygonAsync(settings.Year);

        return View(new CityPlanningBarrioMapViewModel
        {
            PlacementState = settings.PlacementState,
            IsMapAdmin = isMapAdmin,
            UserCampSeasonId = userSeasonId?.ToString() ?? string.Empty,
            SeasonsWithoutCampPolygon = seasonsWithout.ToList(),
            PlacementSchedule = (settings.PlacementOpensOn, settings.PlacementClosesOn, settings.PlacementChangeableUntilOn),
        });
    }

    [HttpGet("BarrioMap/Admin")]
    public async Task<IActionResult> Admin()
    {
        var (error, _) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var settings = await cityPlanningService.GetSettingsAsync();
        if (settings is null) return NotFound(); // no active event
        ViewBag.Settings = settings;
        return View();
    }

    [HttpPost("BarrioMap/Admin/OpenPlacement")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenPlacement()
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        await cityPlanningService.OpenPlacementAsync(user!.Id);
        SetSuccess("Placement forced open — the schedule is overridden until you follow it again.");
        return Redirect("/Settings#city-planning");
    }

    [HttpPost("BarrioMap/Admin/ClosePlacement")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClosePlacement()
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        await cityPlanningService.ClosePlacementAsync(user!.Id);
        SetSuccess("Placement forced closed — the schedule is overridden until you follow it again.");
        return Redirect("/Settings#city-planning");
    }

    [HttpPost("BarrioMap/Admin/FollowPlacementSchedule")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.CityPlanningMapAdmin)]
    public async Task<IActionResult> FollowPlacementSchedule()
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        await cityPlanningService.ClearPlacementOverrideAsync(user!.Id);
        SetSuccess("Placement now follows the schedule.");
        return Redirect("/Settings#city-planning");
    }

    [HttpPost("BarrioMap/Admin/OpenContainerPlacement")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenContainerPlacement()
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var settings = await cityPlanningService.GetSettingsAsync();
        if (settings is null) return NotFound(); // no active event
        await cityPlanningService.OpenContainerPlacementAsync(user!.Id);
        SetSuccess("Container placement phase opened.");
        return RedirectToAction(nameof(Containers), new { year = settings.Year });
    }

    [HttpPost("BarrioMap/Admin/CloseContainerPlacement")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseContainerPlacement()
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var settings = await cityPlanningService.GetSettingsAsync();
        if (settings is null) return NotFound(); // no active event
        await cityPlanningService.CloseContainerPlacementAsync(user!.Id);
        SetSuccess("Container placement phase closed.");
        return RedirectToAction(nameof(Containers), new { year = settings.Year });
    }

    [HttpPost("BarrioMap/Admin/UploadLimitZone")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(11 * 1024 * 1024)] // 10 MB GeoJSON plus multipart overhead; service enforces the file cap.
    public Task<IActionResult> UploadLimitZone(IFormFile? file) =>
        UploadGeoJsonAsync(file, "Limit zone", (f, userId) => cityPlanningService.UpdateLimitZoneFromUploadAsync(f, userId));

    [HttpPost("BarrioMap/Admin/UploadOfficialZones")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(11 * 1024 * 1024)] // 10 MB GeoJSON plus multipart overhead; service enforces the file cap.
    public Task<IActionResult> UploadOfficialZones(IFormFile? file) =>
        UploadGeoJsonAsync(file, "Official zones", (f, userId) => cityPlanningService.UpdateOfficialZonesFromUploadAsync(f, userId));

    [HttpGet("BarrioMap/Admin/DownloadLimitZone")]
    public Task<IActionResult> DownloadLimitZone() =>
        DownloadGeoJsonAsync(s => s.LimitZoneGeoJson, "limit-zone");

    [HttpGet("BarrioMap/Admin/DownloadOfficialZones")]
    public Task<IActionResult> DownloadOfficialZones() =>
        DownloadGeoJsonAsync(s => s.OfficialZonesGeoJson, "official-zones");

    [HttpPost("BarrioMap/Admin/DeleteLimitZone")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteLimitZone() =>
        DeleteAdminResourceAsync("Limit zone", userId => cityPlanningService.DeleteLimitZoneAsync(userId));

    [HttpPost("BarrioMap/Admin/DeleteOfficialZones")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteOfficialZones() =>
        DeleteAdminResourceAsync("Official zones", userId => cityPlanningService.DeleteOfficialZonesAsync(userId));

    [HttpPost("BarrioMap/Admin/UpdatePlacementSchedule")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.CityPlanningMapAdmin)]
    public async Task<IActionResult> UpdatePlacementSchedule(
        int? opensOffset, int? closesOffset, int? changeableUntilOffset)
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        // A non-numeric field binds as null; refuse it rather than silently clearing that day.
        if (!ModelState.IsValid)
        {
            SetError("Schedule days must be whole numbers.");
            return Redirect("/Settings#city-planning");
        }

        var result = await cityPlanningService.UpdatePlacementScheduleAsync(
            opensOffset, closesOffset, changeableUntilOffset, user!.Id);
        if (!result.Success)
        {
            SetError(PlacementScheduleErrorMessage(result.ErrorKey));
            return Redirect("/Settings#city-planning");
        }

        SetSuccess("Placement schedule updated.");
        return Redirect("/Settings#city-planning");
    }

    private static string PlacementScheduleErrorMessage(string? errorKey) => errorKey switch
    {
        "OutOfRange" => $"Schedule days must be within {CityPlanningService.MaxPlacementOffsetDays} days of gate opening.",
        "ClosesBeforeOpens" => "The closing day must not come before the opening day.",
        "ChangeableWithoutClose" => "Set a closing day before a changeable-until day.",
        "ChangeableBeforeCloses" => "The changeable-until day must not come before the closing day.",
        _ => "Invalid placement schedule.",
    };

    /// <summary>File read, size limit and JSON validation belong to the service's *FromUploadAsync method.</summary>
    private async Task<IActionResult> UploadGeoJsonAsync(
        IFormFile? file,
        string namePretty,
        Func<IFormFile?, Guid, Task<GeoJsonUploadResult>> updateFromUploadAsync)
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var result = await updateFromUploadAsync(file, user!.Id);
        if (!result.Success)
        {
            SetError(UploadErrorMessage(result.ErrorKey));
            return RedirectToAction(nameof(Admin));
        }

        SetSuccess($"{namePretty} uploaded.");
        return RedirectToAction(nameof(Admin));
    }

    private static string UploadErrorMessage(string? errorKey) => errorKey switch
    {
        "MissingFile" => "Please select a GeoJSON file to upload.",
        "FileTooLarge" => "File too large. Maximum size is 10 MB.",
        _ => "Invalid GeoJSON file. Please upload a valid JSON file.",
    };

    private async Task<IActionResult> DownloadGeoJsonAsync(
        Func<CityPlanningSettingsDto, string?> selector,
        string filenamePrefix)
    {
        var (error, _) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var settings = await cityPlanningService.GetSettingsAsync();
        if (settings is null) return NotFound(); // no active event
        var content = selector(settings);
        if (content is null) return NotFound();

        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        return File(bytes, "application/geo+json", $"{filenamePrefix}-{settings.Year}.geojson");
    }

    private async Task<IActionResult> DeleteAdminResourceAsync(
        string namePretty,
        Func<Guid, Task> deleteAsync)
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        await deleteAsync(user!.Id);
        SetSuccess($"{namePretty} deleted.");
        return RedirectToAction(nameof(Admin));
    }

    [HttpGet("ContainerMap/{year:int}")]
    public async Task<IActionResult> ContainerMap(int year)
    {
        var (error, user) = await RequireCurrentUserAsync();
        if (error != null) return error;

        // The map's base layers come from the state API, which is keyed to the active event.
        if (await cityPlanningService.GetSettingsAsync() is null) return NotFound(); // no active event

        var isMapAdmin = await IsMapAdminAsync();
        var userCamp = (await cityPlanningService.GetLeadCampsAsync(user.Id, year)).FirstOrDefault();

        // A lead may open the map for their camp under the same Place rule the placement writes enforce.
        if (!isMapAdmin &&
            (userCamp is null || !(await authorizationService.AuthorizeAsync(
                User, new ContainerAuthorizationTarget(userCamp.Id) { Year = year }, ContainerOperationRequirement.Place)).Succeeded))
        {
            return Forbid();
        }

        var (campSlug, campName) = LeadCampDisplay(isMapAdmin, userCamp, year);

        return View(new ContainerMapViewModel
        {
            Year = year,
            IsMapAdmin = isMapAdmin,
            UserCampId = userCamp?.Id.ToString() ?? string.Empty,
            CampSlug = campSlug,
            CampName = campName,
        });
    }

    private static (string Slug, string Name) LeadCampDisplay(bool isMapAdmin, CampInfo? userCamp, int year)
    {
        if (isMapAdmin || userCamp is null) return (string.Empty, string.Empty);
        var season = userCamp.Seasons.First(s => s.Year == year);
        return (userCamp.Slug, season.Name);
    }

    [HttpGet("BarrioMap/Admin/Containers/{year:int}")]
    public async Task<IActionResult> Containers(int year)
    {
        var (error, _) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var settings = await cityPlanningService.GetSettingsAsync();
        var overview = await containerService.GetAdminOverviewAsync(year);

        var vm = new OrgContainerIndexViewModel
        {
            Year = year,
            IsContainerPlacementOpen = settings?.IsContainerPlacementOpen ?? false,
            BarrioGroups = overview
                .OrderBy(g => g.CampName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g with
                {
                    Containers = g.Containers
                        .OrderBy(c => c.Container.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList()
                })
                .ToList()
        };

        return View(vm);
    }

    [HttpPost("BarrioMap/Admin/Containers/{year:int}/Barrios/{campId}/Create")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(55 * 1024 * 1024)] // 5 images × 10 MB plus multipart overhead; service enforces the per-image cap
    public async Task<IActionResult> CreateBarrioContainer(int year, Guid campId, ContainerFormModel model)
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        if (!ModelState.IsValid)
        {
            SetError("Please correct the validation errors.");
            return RedirectToAction(nameof(Containers), new { year });
        }

        var result = await containerService.CreateAsync(model.ToContainerData(campId), user!.Id);
        if (result.ErrorKey is { } key)
        {
            logger.LogWarning("Container create refused for camp {CampId}, year {Year}: {ErrorKey}", campId, year, key);
            SetError(containersLocalizer[key, result.ErrorArgs ?? []].Value);
            return RedirectToAction(nameof(Containers), new { year });
        }

        SetSuccess("Container added.");
        return RedirectToAction(nameof(Containers), new { year });
    }

    [HttpPost("BarrioMap/Admin/Containers/{year:int}/{id}/Edit")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(55 * 1024 * 1024)] // 5 images × 10 MB plus multipart overhead; service enforces the per-image cap
    public async Task<IActionResult> EditContainer(int year, Guid id, ContainerFormModel model)
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var container = await containerService.GetByIdAsync(id);
        if (container is null) return NotFound();

        if (!ModelState.IsValid)
        {
            SetError("Please correct the validation errors.");
            return RedirectToAction(nameof(Containers), new { year });
        }

        var result = await containerService.UpdateAsync(id, model.ToContainerData(container.CampId), user!.Id);
        if (result.ErrorKey is { } key)
        {
            logger.LogWarning("Container update refused for camp {CampId}, year {Year}: {ErrorKey}", container.CampId, year, key);
            SetError(containersLocalizer[key, result.ErrorArgs ?? []].Value);
            return RedirectToAction(nameof(Containers), new { year });
        }

        SetSuccess("Container updated.");
        return RedirectToAction(nameof(Containers), new { year });
    }

    [HttpPost("BarrioMap/Admin/Containers/{year:int}/{id}/Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteContainer(int year, Guid id)
    {
        var (error, user) = await RequireMapAdminAsync();
        if (error is not null) return error;

        var container = await containerService.GetByIdAsync(id);
        if (container is null) return NotFound();

        await containerService.DeleteAsync(id, user!.Id);
        SetSuccess("Container deleted.");
        return RedirectToAction(nameof(Containers), new { year });
    }
}
