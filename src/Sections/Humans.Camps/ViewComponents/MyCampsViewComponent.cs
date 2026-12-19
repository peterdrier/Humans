using Humans.Base.Enums;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Camps.ViewComponents;

/// <summary>The viewer's own plans and memberships, or the profiled human's visible camping affiliation.</summary>
internal sealed class MyCampsViewComponent(ICampManagement campService, ILogger<MyCampsViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(Guid userId, ProfileCardViewMode viewMode)
    {
        if (UserClaimsPrincipal.Identity?.IsAuthenticated != true || UserClaimsPrincipal.GetUserId() is not { } viewerId)
            return Content(string.Empty);

        try
        {
            if (viewMode != ProfileCardViewMode.Self)
            {
                var visible = await campService.GetVisibleCampingAsync();
                return visible.TryGetValue(userId, out var affiliation)
                    ? View(new MyCampsViewModel { Affiliation = affiliation })
                    : Content(string.Empty);
            }

            if (viewerId != userId)
                return Content(string.Empty);

            var plan = await campService.GetMyPlanAsync();
            var settings = await campService.GetSettingsAsync();
            // Open events plus the active one, latest gate opening first.
            var events = settings.Events
                .Where(e => e.RegistrationOpen || e.EventSettingsId == settings.ActiveEventSettingsId)
                .OrderByDescending(e => e.GateOpeningDate)
                .ToList();

            var groups = new List<MyCampsEventGroup>();
            foreach (var campEvent in events)
            {
                var camps = await campService.GetCampsForEventAsync(campEvent.EventSettingsId);
                var memberships = camps
                    .SelectMany(camp => camp.Seasons
                        .SelectMany(season => season.Members
                            .Where(member => member.UserId == userId)
                            .Select(member => new MyCampsMembership
                            {
                                CampSlug = camp.Slug,
                                CampName = season.Name,
                                Status = member.Status,
                            })))
                    .OrderBy(m => m.CampName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (memberships.Count > 0)
                    groups.Add(new MyCampsEventGroup
                    {
                        EventSettingsId = campEvent.EventSettingsId,
                        EventName = campEvent.EventName,
                        Memberships = memberships,
                    });
            }

            if (plan is null && groups.Count == 0)
                return Content(string.Empty);

            return View(new MyCampsViewModel { Events = groups, Plan = plan });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load camping information for profile");
            return Content(string.Empty);
        }
    }
}
