using Humans.Containers.Contracts;
using Humans.Containers.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Containers.Authorization;

/// <summary>An adapter: the rules are <see cref="ContainersCaller"/>'s.</summary>
internal sealed class ContainerAuthorizationHandler(ContainersCaller caller)
    : AuthorizationHandler<ContainerOperationRequirement, ContainerAuthorizationTarget>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ContainerOperationRequirement requirement,
        ContainerAuthorizationTarget resource)
    {
        if (await caller.CanAsync(resource.CampId, resource.EventSettingsId, requirement.Operation))
            context.Succeed(requirement);
    }
}
