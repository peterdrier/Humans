using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Budget.Contracts;
using Humans.Expenses.Authorization;
using Humans.Expenses.Contracts;
using Humans.Permissions.Contracts;
using Humans.Preapprovals.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;

namespace Humans.Expenses.Services;

/// <summary>
/// Who may do what to an expense report: the one copy of the rules, which the services enforce and the
/// authorization handler asks. Deny by default: only the listed paths grant.
/// </summary>
internal sealed class ExpenseCaller(
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles,
    IBudgetService budgetService,
    IPermissionService permissions,
    IPreapprovalService preapprovals)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;

    public async Task<Guid> RequireUserIdAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");

    /// <summary>Admin or Finance Admin.</summary>
    public async Task<bool> IsFinanceAdminAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await ExpenseReportService.IsFinanceAdminAsync(roles, userId, ct);

    /// <summary>The caller, when the operation is open to them. A missing report passes, for the command to refuse.</summary>
    public async Task<Guid> RequireAsync(ExpenseReportDto? report, ExpenseReportOperation op, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (report is not null && !await AllowsAsync(userId, report, op, ct))
            throw new AccessDeniedException($"The caller may not {op} this expense report.");
        return userId;
    }

    public async Task<bool> CanAsync(ExpenseReportDto report, ExpenseReportOperation op, CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await AllowsAsync(userId, report, op, ct);

    private async Task<bool> AllowsAsync(
        Guid userId, ExpenseReportDto report, ExpenseReportOperation op, CancellationToken ct)
    {
        if (op == ExpenseReportOperation.AddNoReceiptLine)
            return await ExpenseReportService.IsFinanceAdminAsync(roles, userId, ct)
                && FinanceAdminMay(ExpenseReportOperation.Edit, report.Status);

        if (await ExpenseReportService.IsFinanceAdminAsync(roles, userId, ct) && FinanceAdminMay(op, report.Status))
            return true;

        if (userId == report.SubmitterUserId && SubmitterMay(op, report.Status))
            return true;

        // A first reviewer holds Endorse only while the report is Submitted, so DeclineLine follows it.
        return op is ExpenseReportOperation.Endorse
                or ExpenseReportOperation.CoordinatorReject
                or ExpenseReportOperation.DeclineLine
                or ExpenseReportOperation.View
            && (op == ExpenseReportOperation.View || report.Status == ExpenseReportStatus.Submitted)
            && await IsFirstReviewerAsync(userId, report, ct);
    }

    private static bool FinanceAdminMay(ExpenseReportOperation op, ExpenseReportStatus status) => op switch
    {
        ExpenseReportOperation.View => true,
        // A finance decision is open only while the report awaits one (the repository's gate).
        ExpenseReportOperation.Approve or ExpenseReportOperation.FinanceReject or ExpenseReportOperation.DeclineLine =>
            status is ExpenseReportStatus.Submitted or ExpenseReportStatus.CoordinatorEndorsed,
        // Filing and fixing a report for a member who cannot. Editing a Submitted or CoordinatorEndorsed
        // report does not send it back a step: the endorsement stands.
        ExpenseReportOperation.Edit or ExpenseReportOperation.SetIban or ExpenseReportOperation.ViewLines =>
            status is ExpenseReportStatus.Draft or ExpenseReportStatus.Submitted or ExpenseReportStatus.CoordinatorEndorsed,
        ExpenseReportOperation.Submit => status == ExpenseReportStatus.Draft,
        ExpenseReportOperation.Endorse or ExpenseReportOperation.CoordinatorReject =>
            status == ExpenseReportStatus.Submitted,
        // The push is queued at approval, so there is nothing to re-queue before it.
        ExpenseReportOperation.RequeueHoldedPush => status == ExpenseReportStatus.Approved,
        _ => false,
    };

    private static bool SubmitterMay(ExpenseReportOperation op, ExpenseReportStatus status) => op switch
    {
        ExpenseReportOperation.View or ExpenseReportOperation.SetIban or ExpenseReportOperation.ViewLines => true,
        ExpenseReportOperation.Edit or ExpenseReportOperation.Submit => status == ExpenseReportStatus.Draft,
        // Approval queues the Holded push, so an Approved report is past withdrawing.
        ExpenseReportOperation.Withdraw =>
            status is ExpenseReportStatus.Submitted or ExpenseReportStatus.CoordinatorEndorsed,
        _ => false,
    };

    /// <summary>
    /// The category's coordinator, or for a pre-approved report (which has no category) a manager of the grant's
    /// program.
    /// </summary>
    private async Task<bool> IsFirstReviewerAsync(Guid userId, ExpenseReportDto report, CancellationToken ct)
    {
        if (report.PreapprovalGrantId is { } grantId)
            return (await PreapprovalGrantQueries.ListManagedGrantIdsAsync(preapprovals, userId, ct)).Contains(grantId);

        // No budget category (an account outside the budget) means no coordinator route at all.
        if (report.BudgetCategoryId is not { } categoryId) return false;
        var category = await budgetService.GetCategoryByIdAsync(categoryId, ct);
        if (category?.TeamId is null)
            return false;

        return await permissions.HasAsync(ExpensesPermissions.Endorse, new Owner(TeamOwner.Kind, category.TeamId.Value), ct);
    }
}
