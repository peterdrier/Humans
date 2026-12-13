using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Google.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime;

namespace Humans.Google.ViewComponents;

internal sealed class CommunityGoogleActivityViewComponent(
    IAuthorizationService authorization,
    IGoogleSyncLogService syncLog,
    IGoogleSyncManagement sync,
    ILogger<CommunityGoogleActivityViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (!(await authorization.AuthorizeAsync(UserClaimsPrincipal, PolicyNames.AdminOnly)).Succeeded)
            return Content(string.Empty);

        try
        {
            var successes = await syncLog.GetRecentAsync(
                from: null, to: null, action: null, source: null, success: true, resourceName: null);
            var latest = successes.FirstOrDefault()?.OccurredAt.ToDateTime(DateTimeZone.Utc);
            var pending = await sync.GetPendingSyncEventCountAsync();
            return View((Latest: latest, Pending: (int?)pending));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read Google sync activity for the admin dashboard");
            return View((Latest: (string?)null, Pending: (int?)null));
        }
    }
}
