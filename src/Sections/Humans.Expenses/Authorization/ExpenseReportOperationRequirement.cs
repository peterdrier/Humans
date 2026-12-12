using Microsoft.AspNetCore.Authorization;

namespace Humans.Expenses.Authorization;

/// <summary>The resource is an <c>ExpenseReportDto</c>.</summary>
internal sealed class ExpenseReportOperationRequirement(ExpenseReportOperation operation) : IAuthorizationRequirement
{
    public ExpenseReportOperation Operation { get; } = operation;
}
