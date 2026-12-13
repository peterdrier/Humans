using Humans.Base.Extensions;
using Humans.Roles.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Roles.Authorization;

internal static class RolesManagerPolicy
{
    public const string Name = "RolesManager";
}

internal sealed class RolesManagerRequirement : IAuthorizationRequirement;

internal sealed class RolesManagerHandler(IRoleManagementService roles) : AuthorizationHandler<RolesManagerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, RolesManagerRequirement requirement)
    {
        if (context.User.GetUserId() is not { } userId) return;
        if ((await roles.GetManagedOwnersAsync(userId)).Count > 0)
            context.Succeed(requirement);
    }
}