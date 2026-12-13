using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Permissions.Authorization;

/// <summary>
/// With an <see cref="Owner"/> resource, checks the surviving account on that owner: a cookie can still carry a
/// merged-away id, and a missing account grants nothing. Without one (a plain policy) the permission must be
/// system-wide, and the caller is checked through <see cref="IPermissionService"/>.
/// </summary>
internal sealed class PermissionHandler(
    IPermissionLookup permissions,
    IPermissionService callerPermissions,
    IUserService users)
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

        if (context.User.GetUserId() is not { } cookieId)
            return;

        if (await users.GetUserInfoAsync(cookieId) is not { } user)
            return;

        if (await permissions.HoldsAsync(user.Id, requirement.Key, owner))
            context.Succeed(requirement);
    }
}
