using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Permissions.Authorization;

/// <summary>
/// Checks the surviving account: a cookie can still carry a merged-away id, and holdings and system roles live on the
/// survivor. A missing account grants nothing. With an <see cref="Owner"/> resource the check is on that owner;
/// without one (a plain policy) the permission must be system-wide.
/// </summary>
internal sealed class PermissionHandler(
    IPermissionLookup permissions,
    IUserService users)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.GetUserId() is not { } cookieId)
            return;

        if (await users.GetUserInfoAsync(cookieId) is not { } user)
            return;

        var held = context.Resource is Owner owner
            ? await permissions.HoldsAsync(user.Id, requirement.Key, owner)
            : await permissions.HoldsAsync(user.Id, requirement.Key);
        if (held)
            context.Succeed(requirement);
    }
}
