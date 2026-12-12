using Humans.Base.Attributes;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Camps.Controllers;

[Route("FreeCamping")]
internal sealed class FreeCampingController(
    ICampManagement camps, IUserService users, IStringLocalizer<CampsResource> localizer)
    : HumansControllerBase(users)
{
    internal const string PlanFeedbackKey = "Camps.CampingPlanFeedback";

    [AllowAnonymous]
    [HttpGet("")]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Index()
    {
        var resources = (await camps.GetFreeCampingAsync()).SingleOrDefault(e => e.Active);
        IReadOnlyList<Guid>? campers = null;
        var canDeclare = false;
        if (resources is not null && IsAuthenticated() && GetCurrentUserId() is { } viewerId)
        {
            var visible = await camps.GetVisibleCampingAsync(resources.EventSettingsId);
            var freeCampers = visible.Where(entry => entry.Key != viewerId && entry.Value.CampId is null)
                .Select(entry => entry.Key).ToList();
            var humans = await UserService.GetUserInfosAsync(freeCampers);
            campers = humans.Values
                .Where(human => !human.IsTombstone)
                .OrderBy(human => human.BurnerName, StringComparer.CurrentCultureIgnoreCase)
                .Select(human => human.Id)
                .Distinct()
                .ToList();
            canDeclare = (await camps.GetMyPlanAsync())?.EventSettingsId == resources.EventSettingsId;
        }

        return View(new FreeCampingViewModel(resources, campers, canDeclare));
    }

    [HttpPost("Plan")]
    [Authorize]
    [ValidateAntiForgeryToken]
    // The edit lives on /Profile/Me, which ticket holders can reach before active membership.
    [AllowBeforeActiveMembership]
    public async Task<IActionResult> Declare(
        Guid eventSettingsId, CampingChoice? choice, CampingVisibility? visibility, Guid? campId)
    {
        var error = !ModelState.IsValid || choice is null
            ? "Camps_Plans_Invalid"
            : await camps.DeclareCampingAsync(eventSettingsId, choice.Value,
                visibility ?? CampingVisibility.Private, campId);
        if (string.Equals(error, "Camps_Plans_Ticket", StringComparison.Ordinal))
        {
            SetError(localizer["Camps_Plans_Ticket"]);
            return RedirectToAction("Me", "Profile");
        }

        TempData[PlanFeedbackKey] = error ?? "Camps_Plans_Saved";
        return RedirectToAction("Me", "Profile", null, "camping-plans");
    }

    [HttpPost("Settings/{eventSettingsId:guid}")]
    [Authorize(Policy = Section.FreeCampingManage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSettings(
        Guid eventSettingsId, string? freeWaterUrl, string? freeCampingMapUrl, string? freeCampingGuide)
    {
        if (ModelState.IsValid && await camps.SaveFreeCampingAsync(eventSettingsId, freeWaterUrl, freeCampingMapUrl, freeCampingGuide))
            SetSuccess("Free Camping settings saved.");
        else
            SetError("Check that the event still exists and that both links start with https://.");

        return RedirectToAction("Index", "Settings", null, "free-camping");
    }
}
