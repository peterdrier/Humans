using Humans.Base.Constants;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Teams.Authorization;

internal static class TeamsManagerPolicy
{
    public const string Name = "TeamsManager";
}

internal sealed class TeamsManagerRequirement : IAuthorizationRequirement;

internal sealed class TeamsManagerHandler(IPermissionService permissions) : AuthorizationHandler<TeamsManagerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, TeamsManagerRequirement requirement)
    {
        if (context.User.GetUserId() is not { } userId) return;
        if (context.User.IsInRole(RoleNames.Admin) || context.User.IsInRole(TeamsRoles.TeamsAdmin)
            || (await permissions.GetOwnersAsync(userId, TeamsPermissions.Manage))
                .Any(owner => string.Equals(owner.Kind, TeamOwner.Kind, StringComparison.Ordinal)))
            context.Succeed(requirement);
    }
}