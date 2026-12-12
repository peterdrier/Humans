using Humans.CityPlanning.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.CityPlanning.Authorization;

/// <summary>An adapter: the rule is <see cref="CityPlanningCaller.IsMapAdminAsync(CancellationToken)"/>.</summary>
internal sealed class CityPlanningMapAdminHandler(CityPlanningCaller caller)
    : AuthorizationHandler<CityPlanningMapAdminRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        CityPlanningMapAdminRequirement requirement)
    {
        if (await caller.IsMapAdminAsync())
            context.Succeed(requirement);
    }
}
