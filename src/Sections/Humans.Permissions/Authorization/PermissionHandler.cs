using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Permissions.Authorization;

/// <summary>
/// With an <see cref="Owner"/> resource, checks the signed-in id on that owner. Without one (a plain policy) the
/// permission must be system-wide, and the caller is checked through <see cref="IPermissionService"/>.
/// </summary>
internal sealed class PermissionHandler(
    IPermissionLookup permissions,
    IPermissionService callerPermissions)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.Resource is not Owner owner)
        {
            if (await callerPermissions.HasAsync(requirement.Key))
                context.Succeed(requirement);
            return;
        }

        if (context.User.GetUserId() is not { } userId)
            return;

        if (await permissions.HoldsAsync(userId, requirement.Key, owner))
            context.Succeed(requirement);
    }
}
