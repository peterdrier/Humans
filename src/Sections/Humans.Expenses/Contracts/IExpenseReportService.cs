using Humans.Base.Interfaces;

namespace Humans.Expenses.Contracts;

/// <summary>
/// The reads behind <c>/Expenses</c> and the Backdoor API. Each one reads the signed-in caller and applies the one view
/// rule: whoever may view a report sees all of it, except the Holded ids and push state, which go to finance admins
/// only. A report the caller may not view throws <see cref="Humans.Base.Authorization.AccessDeniedException"/>.
/// </summary>
public interface IExpenseReportService : IApplicationService
{
    /// <summary>Null when there is no such report.</summary>
    Task<ExpenseReportDto?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Null when there is no such report. <see cref="ExpenseHoldedTimeline.Push"/> is null unless the
    /// caller is a finance admin.</summary>
    Task<ExpenseHoldedTimeline?> GetHoldedTimelineAsync(Guid reportId, CancellationToken ct = default);

    /// <summary>With lines. Null when no line holds the attachment or the report is gone.</summary>
    Task<ExpenseReportDto?> GetReportOwningAttachmentAsync(
        Guid attachmentId, CancellationToken ct = default);

    Task<ExpenseAttachmentDownload?> TryReadAttachmentAsync(
        ExpenseReportDto owningReport,
        Guid attachmentId,
        CancellationToken ct = default);

    /// <summary>
    /// What <c>/Expenses/Review</c> lists for the caller: everything for a finance admin; for anyone else the reports
    /// they may view that they submitted, that are pre-approved, or that book to the active year's budget.
    /// </summary>
    Task<IReadOnlyList<ExpenseReportDto>> GetVisibleReviewQueueAsync(CancellationToken ct = default);

    /// <summary>
    /// All non-draft, non-withdrawn review candidates, whoever asks: Finance's own pages and overview read the
    /// whole queue. Not for a member-facing caller; that is <see cref="GetVisibleReviewQueueAsync"/>.
    /// </summary>
    Task<IReadOnlyList<ExpenseReportDto>> GetReviewQueueAsync(CancellationToken ct = default);
}
