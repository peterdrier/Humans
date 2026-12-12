using Humans.Base.Enums;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Shifts.Authorization;

internal static class ShiftsManagerPolicy
{
    public const string Name = "ShiftsManager";

    internal static async Task<IReadOnlyList<TeamInfo>> ManagedTeamsAsync(
        Guid actor, ITeamService teams, IPermissionService permissions, CancellationToken ct = default)
    {
        var owners = (await permissions.GetOwnersAsync(actor, ShiftsPermissions.Manage, ct)).ToHashSet();
        if (owners.Count == 0) return [];
        return (await teams.GetTeamsAsync(ct)).Values
            .Where(t => t.SystemTeamType == SystemTeamType.None && owners.Contains(TeamOwner.Of(t.Id)))
            .ToArray();
    }
}

internal sealed class ShiftsManagerRequirement : IAuthorizationRequirement;

internal sealed class ShiftsManagerHandler(IPermissionService permissions, ITeamService teams) : AuthorizationHandler<ShiftsManagerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ShiftsManagerRequirement requirement)
    {
        if (context.User.GetUserId() is not { } userId) return;
        if ((await ShiftsManagerPolicy.ManagedTeamsAsync(userId, teams, permissions)).Count > 0)
            context.Succeed(requirement);
    }
}
