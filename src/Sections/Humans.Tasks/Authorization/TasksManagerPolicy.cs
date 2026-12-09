using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Tasks.Contracts;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Tasks.Authorization;

/// <summary>Holds <see cref="TasksPermissions.Manage"/> on some team. Decides who sees the task-managing MCP tools.</summary>
internal static class TasksManagerPolicy
{
    public const string Name = "TasksManager";
}

internal sealed class TasksManagerRequirement : IAuthorizationRequirement;

internal sealed class TasksManagerHandler(IPermissionService permissions) : AuthorizationHandler<TasksManagerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, TasksManagerRequirement requirement)
    {
        if (context.User.GetUserId() is not { } userId)
            return;

        var managed = await permissions.GetOwnersAsync(userId, TasksPermissions.Manage);
        if (managed.Any(o => string.Equals(o.Kind, TeamOwner.Kind, StringComparison.Ordinal)))
            context.Succeed(requirement);
    }
}
