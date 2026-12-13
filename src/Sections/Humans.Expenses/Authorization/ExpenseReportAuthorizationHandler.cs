using Humans.Expenses.Contracts;
using Humans.Expenses.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Expenses.Authorization;

/// <summary>Asks <see cref="ExpenseCaller"/>, which holds the rules the services enforce.</summary>
internal sealed class ExpenseReportAuthorizationHandler(ExpenseCaller expenseCaller)
    : AuthorizationHandler<ExpenseReportOperationRequirement, ExpenseReportDto>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ExpenseReportOperationRequirement requirement,
        ExpenseReportDto resource)
    {
        if (await expenseCaller.CanAsync(resource, requirement.Operation))
            context.Succeed(requirement);
    }
}
