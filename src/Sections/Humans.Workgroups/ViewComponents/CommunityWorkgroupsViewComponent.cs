using Humans.Base.Authorization;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime;

namespace Humans.Workgroups.ViewComponents;

internal sealed class CommunityWorkgroupsViewComponent(
    IAuthorizationService authorization,
    IWorkgroupService workgroups,
    IClock clock,
    ILogger<CommunityWorkgroupsViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (!(await authorization.AuthorizeAsync(UserClaimsPrincipal, PolicyNames.BoardOrAdmin)).Succeeded)
            return Content(string.Empty);

        try
        {
            var register = await workgroups.GetRegisterAsync();
            var active = register.Where(group => group.Status == WorkgroupStatus.Active).ToList();
            var now = clock.GetCurrentInstant();
            var cutoff = now - Duration.FromDays(30);
            var recent = active.Count(group => group.LastActivityAt(now) is { } activity && activity >= cutoff && activity <= now);
            return View((Recent: (int?)recent, Active: active.Count));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read workgroup activity for the admin dashboard");
            return View((Recent: (int?)null, Active: 0));
        }
    }
}
