using Humans.Users.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Users.Authorization;

/// <summary>Self, or Users Admin / Admin; Board for View only. The rule lives in <see cref="UsersCaller"/>.</summary>
internal sealed class UserEmailAuthorizationHandler(UsersCaller caller)
    : AuthorizationHandler<UserEmailOperationRequirement, Guid>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        UserEmailOperationRequirement requirement,
        Guid targetUserId)
    {
        if (await caller.CanReachEmailsAsync(targetUserId, requirement == UserEmailOperations.View))
            context.Succeed(requirement);
    }
}
