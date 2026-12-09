using Humans.Settings.Contracts;
using Humans.Rideshare.Contracts;
using Humans.Base.Controllers;
using Humans.Rideshare.Models;
using Humans.Rideshare.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Rideshare.Controllers;

[Authorize(Policy = RidesharePolicies.Read)]
[Route("Rideshare/Admin")]
internal sealed class RideshareAdminController(
    IRideshareService rideshare,
    ISettingsService settingsService,
    IUserService users,
    IStringLocalizer<RideshareResource> localizer,
    IClock clock,
    ILogger<RideshareAdminController> logger) : HumansControllerBase(users)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var snapshot = await rideshare.GetSnapshotAsync(settingsService.GetActiveEventSettings()?.Id);
        return View(RideshareSettingsViewModel.From(snapshot));
    }

    [HttpPost("")]
    [Authorize(Policy = RidesharePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(RideshareSettingsViewModel model)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();

        var eventSettingsId = model.EventSettingsId;
        var save = ModelState.IsValid ? model.ToSave() : null;
        if (save is null)
        {
            if (ModelState.IsValid) ModelState.AddModelError(string.Empty, "Every window date must be a valid date (yyyy-mm-dd).");
            model.Stats = (await rideshare.GetSnapshotAsync(eventSettingsId)).Stats();
            return View(model);
        }

        var result = await rideshare.SaveSettingsAsync(eventSettingsId, save, userId);
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Rideshare settings save for event {EventSettingsId} rejected: rule {Rule}", eventSettingsId, refusal.Key);
            ModelState.AddModelError(string.Empty, localizer[refusal.Key, refusal.Args]);
            model.Stats = (await rideshare.GetSnapshotAsync(eventSettingsId)).Stats();
            return View(model);
        }

        SetSuccess($"Rideshare settings for {model.EventName} saved.");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("Day")]
    public async Task<IActionResult> Day(string? date)
    {
        var snapshot = await rideshare.GetSnapshotAsync(settingsService.GetActiveEventSettings()?.Id);
        var day = RideshareDates.Parse(date) ?? RideshareDates.Today(clock);
        return View(DayViewModel.Build(snapshot, day));
    }
}
