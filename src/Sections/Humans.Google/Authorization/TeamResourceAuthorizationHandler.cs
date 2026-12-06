using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Humans.Base.Authorization;
using Humans.Google.Services;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Google.Authorization;

/// <summary>
/// TeamsAdmin and Admin manage any team; anyone else needs the manage check on the team's department, so sub-team
/// coordinators do not pass. Board reads the page through Teams' Read policy and manages nothing.
/// </summary>
internal sealed class TeamResourceAuthorizationHandler(
    ITeamResourceManagement teamResources,
    IUserService users)
    : AuthorizationHandler<TeamResourceManageRequirement, TeamInfo>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        TeamResourceManageRequirement requirement,
        TeamInfo resource)
    {
        if (TeamsRoles.IsTeamsAdmin(context.User) || RoleChecks.IsAdmin(context.User))
        {
            context.Succeed(requirement);
            return;
        }

        if (context.User.GetUserId() is not { } userId)
            return;

        var viewer = await users.GetUserInfoAsync(userId);
        if (viewer is null)
            return;

        var departmentId = resource.ParentTeamId ?? resource.Id;
        if (await teamResources.CanManageTeamResourcesAsync(
                departmentId, viewer.Id))
            context.Succeed(requirement);
    }
}
