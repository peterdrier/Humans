using Humans.Google.Services;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Google.Authorization;

/// <summary>
/// Asks <see cref="GoogleCaller"/>, which holds the rule the service enforces. Board reads the page through Teams'
/// Read policy and manages nothing.
/// </summary>
internal sealed class TeamResourceAuthorizationHandler(GoogleCaller caller)
    : AuthorizationHandler<TeamResourceManageRequirement, TeamInfo>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        TeamResourceManageRequirement requirement,
        TeamInfo resource)
    {
        if (await caller.CanManageTeamResourcesAsync(resource))
            context.Succeed(requirement);
    }
}
