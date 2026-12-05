using Humans.Containers.Contracts;
using Humans.Users.Contracts;
using System.Security.Claims;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Contracts;
using Humans.Settings.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Containers.Authorization;

internal sealed class ContainerAuthorizationHandler(
    ICampService campService,
    ICityPlanningService cityPlanningService,
    ISettingsService settingsService,
    IUserService users)
    : AuthorizationHandler<ContainerOperationRequirement, ContainerAuthorizationTarget>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ContainerOperationRequirement requirement,
        ContainerAuthorizationTarget resource)
    {
        if (CampsRoles.IsCampsAdmin(context.User))
        {
            context.Succeed(requirement);
            return;
        }

        var userIdClaim = context.User.FindFirst(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim.Value, out var userId))
        {
            return;
        }

        var viewer = await users.GetUserInfoAsync(userId);
        if (viewer is null) return;

        if (await cityPlanningService.IsCityPlanningTeamMemberAsync(viewer.Id))
        {
            context.Succeed(requirement);
            return;
        }

        // No year and no active event: nothing to authorize.
        var activeYear = settingsService.GetActiveEventSettings() is { Year: > 0 } active ? active.Year : (int?)null;
        if ((resource.Year ?? activeYear) is not { } year)
        {
            return;
        }

        var camp = (await campService.GetCampsForYearAsync(year))
            .FirstOrDefault(c => c.Id == resource.CampId);
        if (camp?.Seasons.Any(s => s.Year == year && s.IsLead(viewer.Id)) != true)
        {
            return;
        }

        if (requirement.Operation == ContainerOperation.Place
            && !await cityPlanningService.IsContainerPlacementOpenAsync(year))
        {
            return;
        }

        context.Succeed(requirement);
    }
}
