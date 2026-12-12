using NodaTime;
using Humans.Issues.Contracts;
using Humans.Issues.Domain;

namespace Humans.Issues.Services;

internal interface IIssuesService : IIssueTriage
{
    Task<IReadOnlyList<Humans.Users.Contracts.UserInfo>> GetAssignableUsersAsync(Guid issueId, CancellationToken ct = default);

    /// <summary>
    /// Deletes issues terminal for at least 6 months, with their screenshot files. Returns rows removed.
    /// </summary>
    Task<int> PurgeExpiredAsync(CancellationToken ct = default);

    /// <summary>
    /// Open + Triage issues in the caller's sections, plus their own; all of them for Admin; none for system callers.
    /// <c>InProgress</c> counts for nobody.
    /// </summary>
    Task<int> GetActionableCountAsync(CancellationToken ct = default);

    /// <summary>Filed by the signed-in caller, their active roles noted in the context.</summary>
    Task<IssueSubmissionResult> SubmitIssueAsync(
        IssueCategory category,
        string title,
        string description,
        string? section,
        string? pageUrl,
        string? userAgent,
        string? additionalContext,
        IFormFile? screenshot,
        LocalDate? dueDate = null,
        CancellationToken ct = default);

    /// <summary>Empty unless the caller is an Admin.</summary>
    Task<IReadOnlyList<DistinctReporterRow>> GetDistinctReportersAsync(CancellationToken ct = default);
}

internal sealed record DistinctReporterRow(Guid UserId, string DisplayName, int Count);

/// <summary>A saved issue or an upload refusal the member-facing controller localizes.</summary>
internal sealed record IssueSubmissionResult(Issue? Issue, string? ErrorKey = null);
