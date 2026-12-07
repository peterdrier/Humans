using Humans.Settings.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Rideshare.Domain;
using Humans.Rideshare.Models;
using Humans.Rideshare.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Rideshare.Controllers;

[ApiController]
[Authorize(Policy = PolicyNames.AppAccess)]
[Route("api/rideshare")]
internal sealed class RideshareApiController(
    IRideshareService rideshare,
    ISettingsService settingsService,
    IUserService users,
    IStringLocalizer<RideshareResource> localizer,
    IClock clock,
    ILogger<RideshareApiController> logger) : ApiControllerBase(users)
{
    [HttpGet("board")]
    public async Task<IActionResult> Board([FromQuery] string? date, [FromQuery] RideshareDirection? direction)
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        var snapshot = await rideshare.GetSnapshotAsync(settingsService.GetActiveEventSettings()?.Id);
        var dir = direction ?? RideshareDirection.Inbound;
        var day = RideshareDates.Parse(date) ?? BoardViewModel.DefaultDate(snapshot.Settings, dir, RideshareDates.Today(clock));

        var trips = snapshot.JoinableTrips(day, dir);
        var requests = snapshot.ActiveRequests(day, dir);
        var people = await UserService.GetUserInfosAsync(
            trips.Select(t => t.UserId).Concat(requests.Select(r => r.UserId)));

        var json = BoardFeatureCollection.Build(snapshot, day, dir, userId, people, localizer, logger);
        return Content(json, "application/geo+json");
    }
}
