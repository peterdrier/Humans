using Humans.Base.Constants;
using Humans.Shifts.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Camps.Authorization;

internal sealed class CampComplianceAccessHandler(
    IShiftService shiftManagement)
    : AuthorizationHandler<CampComplianceAccessRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        CampComplianceAccessRequirement requirement)
    {
        var user = context.User;

        if (user.IsInRole(RoleNames.Admin) || user.IsInRole(RoleNames.Board) || user.IsInRole(CampsRoles.CampsAdmin))
        {
            context.Succeed(requirement);
            return;
        }

        if (await shiftManagement.CanManageOrApproveAnyShiftsAsync())
            context.Succeed(requirement);
    }
}
