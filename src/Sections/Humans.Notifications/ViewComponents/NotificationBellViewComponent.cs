using Humans.Notifications.Models;
using Humans.Notifications.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Notifications.ViewComponents;

internal sealed class NotificationBellViewComponent(INotificationInboxService inbox) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (UserClaimsPrincipal.Identity?.IsAuthenticated != true)
            return Content(string.Empty);

        var result = await inbox.GetInboxAsync(HttpContext.RequestAborted, badgeOnly: true);
        return View(new NotificationBadgeViewModel(result.Unread.Count, result.Incomplete));
    }
}
