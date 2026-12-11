using Humans.Budget.Contracts;
using Humans.Budget.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Budget.Authorization;

/// <summary>Adapts the service's rule for views and controllers; the service reads the same caller.</summary>
internal sealed class BudgetAuthorizationHandler(IBudgetManagement budget)
    : AuthorizationHandler<BudgetOperationRequirement, BudgetCategorySnapshot>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        BudgetOperationRequirement requirement,
        BudgetCategorySnapshot resource)
    {
        var allowed = requirement == BudgetOperationRequirement.View
            ? await budget.CanViewCategoryAsync(resource)
            : await budget.CanEditCategoryAsync(resource);
        if (allowed)
            context.Succeed(requirement);
    }
}
