using Humans.Base.Attributes;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Onboarding.Services;
using Humans.Users.Contracts;

namespace Humans.Onboarding.Controllers;

[Authorize]
[AllowBeforeActiveMembership]
internal sealed class GuestController(
    IUserService userService,
    IOnboardingWidgetState widgetState) : HumansControllerBase(userService)
{
    public async Task<IActionResult> Index()
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null)
        {
            return Challenge();
        }

        var step = await widgetState.GetCurrentStepAsync(user.Id);
        if (step != OnboardingWidgetStep.Complete)
        {
            return RedirectToAction("Index", "OnboardingWidget");
        }

        return View(user);
    }
}
