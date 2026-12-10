using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Finance.Contracts;
using Humans.Base.Authorization;
using Humans.Budget.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Budget.Authorization;

internal sealed class BudgetAuthorizationHandler(IPermissionLookup permissions, IUserService users)
    : AuthorizationHandler<BudgetOperationRequirement, BudgetCategorySnapshot>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        BudgetOperationRequirement requirement,
        BudgetCategorySnapshot resource)
    {
        if (FinanceRoles.IsFinanceAdmin(context.User))
        {
            context.Succeed(requirement);
            return;
        }

        if (resource.BudgetGroup?.IsRestricted == true)
            return;

        if (resource.BudgetGroup?.IsTicketingGroup == true)
            return;

        var viewing = requirement == BudgetOperationRequirement.View;
        if (!viewing && (resource.BudgetGroup?.BudgetYear?.IsArchived == true || !resource.TeamId.HasValue))
            return;

        if (context.User.GetUserId() is not { } userId)
            return;

        var viewer = await users.GetUserInfoAsync(userId);
        if (viewer is null) return;
        if (viewing
                ? (await permissions.GetOwnersOfAsync(viewer.Id, BudgetPermissions.Edit)).Count > 0
                : await permissions.HoldsAsync(viewer.Id, BudgetPermissions.Edit, new Owner(TeamOwner.Kind, resource.TeamId!.Value)))
        {
            context.Succeed(requirement);
        }
    }
}
