using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Issues.Contracts;

/// <summary>The triage surface behind <c>/api/backdoor/issues</c>.</summary>
/// <remarks>
/// Every member reads the signed-in caller and their roles itself and refuses anything outside that person's reach,
/// so a key reaches exactly as far as its holder does in the browser. Reads answer nothing to system callers; writes
/// refuse them. The caller's name goes on every audit entry.
/// </remarks>
public interface IIssueTriage : IApplicationService
{
    Task<IReadOnlyList<IssueListSnapshot>> GetIssueListAsync(
        IssueListFilter filter,
        CancellationToken ct = default);

    /// <summary>
    /// Null when the issue does not exist <em>or</em> the caller may not see it: deliberately
    /// indistinguishable, so an id is not an oracle for issues outside the caller's queue.
    /// </summary>
    Task<IssueDetail?> GetIssueByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Null when the issue is missing or out of reach (as <see cref="GetIssueByIdAsync"/>), has no screenshot, or its
    /// file is gone.
    /// </summary>
    Task<IssueScreenshot?> GetScreenshotAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> when the issue is gone or out of reach, again
    /// indistinguishable.
    /// </summary>
    Task<IReadOnlyList<IssueThreadEvent>> GetThreadAsync(
        Guid issueId, CancellationToken ct = default);

    /// <summary>Returns the new id, or null when the reporter is unknown. Screenshot and browser context have no machine equivalent.</summary>
    /// <remarks>
    /// The caller (the key owner) need not be the reporter. The <c>IssueCreated</c> audit entry, naming the caller, is
    /// the only record of who filed it: the row carries the reporter alone.
    /// </remarks>
    Task<Guid?> CreateIssueAsync(
        Guid reporterUserId,
        IssueCategory category,
        string title,
        string description,
        string? section,
        LocalDate? dueDate = null,
        CancellationToken ct = default);

    /// <summary>
    /// The caller's comment. A reporter's comment on a terminal issue reopens it.
    /// <paramref name="resolveOnPost"/> is honoured for handlers only. A missing result covers both a gone issue and
    /// one out of reach. Comment-write failures propagate; a failed resolution returns no comment.
    /// </summary>
    Task<IssueCommentResult> PostCommentAsync(
        Guid issueId, string content,
        bool resolveOnPost = false, CancellationToken ct = default);

    Task<IssueMutationResult> UpdateStatusAsync(
        Guid issueId, IssueStatus newStatus, CancellationToken ct = default);

    Task<IssueMutationResult> UpdateAssigneeAsync(
        Guid issueId, Guid? newAssigneeUserId, CancellationToken ct = default);

    Task<IssueMutationResult> UpdateSectionAsync(
        Guid issueId, string? newSection, CancellationToken ct = default);

    Task<IssueMutationResult> SetGitHubIssueNumberAsync(
        Guid issueId, int? githubIssueNumber, CancellationToken ct = default);
}

public sealed record IssueCommentInfo(Guid Id, string Content, Instant CreatedAt);

public sealed record IssueListSnapshot(
    Guid Id,
    IssueStatus Status,
    IssueCategory Category,
    string? Section,
    string Title,
    string Description,
    string? PageUrl,
    string? UserAgent,
    string? AdditionalContext,
    Guid ReporterUserId,
    string? ReporterDisplayName,
    string? ReporterEmail,
    string? ReporterPreferredLanguage,
    Instant CreatedAt,
    Instant UpdatedAt,
    Instant? ResolvedAt,
    LocalDate? DueDate,
    string? ScreenshotStoragePath,
    int CommentCount,
    Guid? AssigneeUserId,
    string? AssigneeDisplayName,
    int? GitHubIssueNumber);

/// <summary>Dependency failures carry a safe message, not diagnostics.</summary>
public sealed record IssueMutationResult(bool Succeeded, bool NotFound, string? ErrorMessage, bool Rejected = false,
    string? ErrorKey = null, int? ErrorLimit = null)
{
    public static IssueMutationResult Success() => new(true, false, null);
    public static IssueMutationResult Missing(string message) => new(false, true, message);
    public static IssueMutationResult Refused(string message, string? errorKey = null, int? errorLimit = null) =>
        new(false, false, message, true, errorKey, errorLimit);
    public static IssueMutationResult Failed(string message) => new(false, false, message);
}

/// <summary>A posted comment, an explicit missing outcome, or no comment when resolution failed.</summary>
public sealed record IssueCommentResult(IssueCommentInfo? Comment, bool NotFound = false);

/// <summary>The content type was validated at upload.</summary>
public sealed record IssueScreenshot(byte[] Content, string ContentType);
