using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Settings.Models;
using Humans.Settings.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Settings.Controllers;

/// <summary>
/// At <c>/Settings/Admin</c>, not <c>/Admin/Settings</c>: top-level <c>/Admin/*</c> is frozen. Takes
/// <see cref="ISettingsWriteService"/> because the event-settings write is off the cross-section contract.
/// </summary>
[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("Settings/Admin")]
internal sealed class SettingsAdminController(
    ISettingsWriteService settingsService,
    IUserService userService) : HumansControllerBase(userService)
{
    [HttpPost("")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(EventSettingsViewModel model, CancellationToken ct = default)
    {
        if (!ModelState.IsValid)
            return ShowForm(model);

        var parsed = EventSettingsFormMapper.Parse(model);
        if (!parsed.Success)
        {
            foreach (var error in parsed.Errors)
                ModelState.AddModelError(error.FieldName, error.Message);
            return ShowForm(model);
        }

        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var result = await settingsService.SaveEventSettingsAsync(parsed.Settings!, actor.Id, ct);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage!);
            return ShowForm(model);
        }

        SetSuccess("Event settings saved.");
        // By id, not bare: the /Settings#event tab defaults to the active row, so a
        // row just deactivated is only reachable by naming its id.
        return Redirect($"/Settings?event={parsed.Settings!.Id}#event");
    }

    [HttpPost("TimeZone")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TimeZone(string timeZoneId, CancellationToken ct = default)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var result = await settingsService.SaveTimeZoneAsync(timeZoneId ?? string.Empty, actor.Id, ct);
        if (!result.Succeeded)
            return BackToTab(result.ErrorMessage!);

        SetSuccess("Timezone saved.");
        return Redirect("/Settings#event");
    }

    [HttpPost("Retention")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Retention(int days, CancellationToken ct = default)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var result = await settingsService.SaveRetentionDaysAsync(days, actor.Id, ct);
        if (result.Succeeded)
            SetSuccess("Retention period saved.");
        else
            SetError(result.ErrorMessage!);
        return Redirect("/Settings#retention");
    }

    [HttpPost("Activate/{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Activate(Guid id, CancellationToken ct = default)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var result = await settingsService.ActivateEventSettingsAsync(id, actor.Id, ct);
        if (!result.Succeeded)
            return BackToTab(result.ErrorMessage!);

        SetSuccess("Event made active.");
        return Redirect($"/Settings?event={id}#event");
    }

    private IActionResult BackToTab(string message)
    {
        SetError(message);
        return Redirect("/Settings#event");
    }

    private ViewResult ShowForm(EventSettingsViewModel model)
    {
        ViewData[nameof(EventSettingsViewModel)] = model;
        return View("~/Views/Settings/Index.cshtml");
    }
}
