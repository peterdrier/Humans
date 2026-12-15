using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Humans.Users.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Users.ViewComponents;

/// <summary>The widget gallery's Users-section samples, rendered against the signed-in human.</summary>
/// <remarks>
/// A chrome-slot contribution takes no arguments, so this reads the current user from claims.
/// </remarks>
internal sealed class UsersGalleryViewComponent(IUserService userService, IStringLocalizer<UsersResource> localizer) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (UserClaimsPrincipal.GetUserId() is not { } currentUserId)
            return Content(string.Empty);

        var info = await userService.GetUserInfoAsync(currentUserId);
        var sample = new ProfileSummaryViewModel
        {
            UserId = currentUserId,
            Email = info?.Email,
            MembershipStatus = "Active",
            IsSuspended = false,
            PreferredLanguage = info?.PreferredLanguage,
            Teams = [localizer["Users_Gallery_SampleTeam"].Value],
        };
        return View(new UsersGalleryViewModel(currentUserId, sample));
    }
}

internal sealed record UsersGalleryViewModel(Guid CurrentUserId, ProfileSummaryViewModel Sample);
