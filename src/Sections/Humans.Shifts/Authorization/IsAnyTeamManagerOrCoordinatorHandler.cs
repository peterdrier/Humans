using Humans.Shifts.Contracts;
using Humans.Base.Constants;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Shifts.Authorization;

/// <summary>
/// A privileged dashboard role OR <see cref="ShiftsPermissions.Manage"/> or <see cref="ShiftsPermissions.Approve"/>
/// on any team, in one handler because a policy's requirements AND.
/// </summary>
internal sealed class IsAnyTeamManagerOrCoordinatorHandler(
    IShiftService shiftManagement)
    : AuthorizationHandler<IsAnyTeamManagerOrCoordinatorRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        IsAnyTeamManagerOrCoordinatorRequirement requirement)
    {
        var user = context.User;

        // Same role list as ShiftsPolicies.Read; spares the common admin path a service call.
        if (user.IsInRole(RoleNames.Admin)
            || user.IsInRole(RoleNames.Board)
            || user.IsInRole(ShiftsRoles.ShiftsAdmin))
        {
            context.Succeed(requirement);
            return;
        }

        if (await shiftManagement.CanManageOrApproveAnyShiftsAsync())
            context.Succeed(requirement);
    }
}
