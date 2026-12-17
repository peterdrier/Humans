using Humans.Base.Attributes;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Holded.Contracts;
using Humans.Workgroups.Domain;
using NodaTime;

namespace Humans.Workgroups.Services;

/// <summary>
/// Writes read the caller and check it themselves: the register lifecycle, budget, email group and status requests
/// take Board or Admin; membership decisions a coordinator of the group; member work a current member; Apply, Join,
/// Leave and comments any signed-in person. Anyone else, an anonymous caller or a system job gets
/// <see cref="Humans.Base.Authorization.AccessDeniedException"/>.
/// </summary>
internal interface IWorkgroupService : IApplicationService
{
    /// <summary>Every register entry, whatever its status, with its children.</summary>
    Task<IReadOnlyList<WorkgroupInfo>> GetRegisterAsync(CancellationToken ct = default);

    Task<WorkgroupInfo?> GetBySlugAsync(string slug, CancellationToken ct = default);

    Task<WorkgroupInfo?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>Groups this person is a current member of, whatever their role.</summary>
    Task<IReadOnlyList<WorkgroupInfo>> GetForMemberAsync(Guid userId, CancellationToken ct = default);

    /// <summary>The applicant becomes the first coordinator; the group starts Applied and the Board is notified.</summary>
    Task<WorkgroupMutationResult<Guid>> ApplyAsync(WorkgroupApplication application, CancellationToken ct = default);

    /// <summary>Asks to join: a pending row in the coordinators' live work. Nothing else changes until a decision.</summary>
    Task<WorkgroupMutationResult> JoinAsync(Guid workgroupId, CancellationToken ct = default);

    /// <summary>The authorized caller admits a pending request: MemberJoined, audit, notice, Drive sync.</summary>
    Task<WorkgroupMutationResult> ApproveMemberAsync(
        Guid workgroupId, Guid userId, CancellationToken ct = default);

    /// <summary>The authorized caller declines a pending request. Audited; the person is told, without a reason.</summary>
    Task<WorkgroupMutationResult> DeclineMemberAsync(
        Guid workgroupId, Guid userId, CancellationToken ct = default);

    /// <summary>The authorized caller adds a person directly, no request needed. Same record as an approval.</summary>
    Task<WorkgroupMutationResult> AddMemberAsync(
        Guid workgroupId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Leaves an Active group. The last coordinator must name a replacement first.
    /// </summary>
    Task<WorkgroupMutationResult> LeaveAsync(
        Guid workgroupId,
        Guid? replacementCoordinatorUserId,
        CancellationToken ct = default);

    /// <summary>
    /// Deliberately unmetered: rationing it would be the section judging a group quiet, which is the Board's call.
    /// </summary>
    Task<WorkgroupMutationResult> RequestStatusAsync(Guid workgroupId, string? question, CancellationToken ct = default);

    /// <summary>Register fields. A changed deliverable sentence writes a ScopeChanged entry.</summary>
    Task<WorkgroupMutationResult> EditRegisterAsync(
        Guid workgroupId, WorkgroupRegisterEdit edit, CancellationToken ct = default);

    /// <summary>
    /// One or two coordinators selected by members of an Active group.
    /// </summary>
    Task<WorkgroupMutationResult> SetCoordinatorsAsync(
        Guid workgroupId,
        IReadOnlyList<Guid> coordinatorUserIds,
        CancellationToken ct = default);

    /// <summary>One or two coordinators appointed through the Board/Admin route, including on frozen groups.</summary>
    Task<WorkgroupMutationResult> AppointCoordinatorsAsync(
        Guid workgroupId,
        IReadOnlyList<Guid> coordinatorUserIds,
        CancellationToken ct = default);

    Task<WorkgroupMutationResult<Guid>> CreateMeetingAsync(
        Guid workgroupId, WorkgroupMeetingSave save, CancellationToken ct = default);

    Task<WorkgroupMutationResult> UpdateMeetingAsync(Guid meetingId, WorkgroupMeetingSave save, CancellationToken ct = default);

    Task<WorkgroupMutationResult> DeleteMeetingAsync(Guid meetingId, CancellationToken ct = default);

    /// <summary>Member kinds only; system kinds are refused.</summary>
    Task<WorkgroupMutationResult<Guid>> AddLogEntryAsync(
        Guid workgroupId, WorkgroupLogEntrySave save, CancellationToken ct = default);

    Task<WorkgroupMutationResult> UpdateLogEntryAsync(Guid entryId, WorkgroupLogEntrySave save, CancellationToken ct = default);

    /// <summary>Deletes a member log entry. Audited, because the log itself keeps no tombstone.</summary>
    Task<WorkgroupMutationResult> DeleteLogEntryAsync(Guid entryId, CancellationToken ct = default);

    /// <summary>A member ends the group: Dormant with reason Delivered or Abandoned.</summary>
    Task<WorkgroupMutationResult> MarkDoneAsync(
        Guid workgroupId, WorkgroupDormantReason reason, CancellationToken ct = default);

    Task<WorkgroupMutationResult<Guid>> CreateDocumentAsync(
        Guid workgroupId, WorkgroupDocumentSave save, CancellationToken ct = default);

    /// <summary>Last write wins. Refused once the document is Delivered — the body is frozen.</summary>
    Task<WorkgroupMutationResult> UpdateDocumentAsync(
        Guid documentId, WorkgroupDocumentSave save, CancellationToken ct = default);

    /// <summary>Publishes a Draft. Requires a non-empty body; activity stays on the register.</summary>
    Task<WorkgroupMutationResult> PublishDocumentAsync(Guid documentId, CancellationToken ct = default);

    /// <summary>Opens the comment period. Published documents with at least one category only.</summary>
    Task<WorkgroupMutationResult> OpenCommentsAsync(
        Guid documentId, WorkgroupCommentWindow window, CancellationToken ct = default);

    /// <summary>Closes the window early or on time. Comments stay visible, read-only.</summary>
    Task<WorkgroupMutationResult> CloseCommentsAsync(Guid documentId, CancellationToken ct = default);

    /// <summary>Delivers to the audience: freezes the body and puts the Board on the clock.</summary>
    Task<WorkgroupMutationResult> DeliverDocumentAsync(Guid documentId, CancellationToken ct = default);

    /// <summary>Any signed-in human, while the window is open, in one of the document's categories.</summary>
    Task<WorkgroupMutationResult<Guid>> AddCommentAsync(
        Guid documentId, string category, string body, CancellationToken ct = default);

    /// <summary>The group's answer to one comment. Allowed after the window closes.</summary>
    Task<WorkgroupMutationResult> RespondToCommentAsync(
        Guid commentId,
        WorkgroupCommentDisposition disposition,
        string? response,
        CancellationToken ct = default);

    /// <summary>One disposition and response applied to every still-Pending comment in a category.</summary>
    Task<WorkgroupMutationResult> RespondToCategoryAsync(
        Guid documentId,
        string category,
        WorkgroupCommentDisposition disposition,
        string? response,
        CancellationToken ct = default);

    /// <summary>Moderation with a reason. Audited; the text stays readable to admins.</summary>
    Task<WorkgroupMutationResult> HideCommentAsync(Guid commentId, string reason, CancellationToken ct = default);

    /// <summary>
    /// Creates the Drive subfolder before flipping the status: a folder failure leaves the group Applied, so the
    /// Secretary can retry.
    /// </summary>
    [ExternalWrite]
    Task<WorkgroupMutationResult> RegisterAsync(Guid workgroupId, CancellationToken ct = default);

    Task<WorkgroupMutationResult> ReferAsync(Guid workgroupId, string? note, CancellationToken ct = default);

    Task<WorkgroupMutationResult> RefuseAsync(Guid workgroupId, string reasons, CancellationToken ct = default);

    Task<WorkgroupMutationResult> WithdrawAsync(Guid workgroupId, string reasons, CancellationToken ct = default);

    /// <summary>Closes a quiet group: Dormant with reason Quiet and the written reasons.</summary>
    Task<WorkgroupMutationResult> CloseAsync(Guid workgroupId, string reasons, CancellationToken ct = default);

    /// <summary>Reverses Dormant: the page unfreezes and the Drive folder goes writable again.</summary>
    Task<WorkgroupMutationResult> ReactivateAsync(Guid workgroupId, CancellationToken ct = default);

    /// <summary>Bootstrapping: applies on behalf, backdated, immediately Active.</summary>
    [ExternalWrite]
    Task<WorkgroupMutationResult<Guid>> RegisterExistingAsync(WorkgroupBootstrap bootstrap, CancellationToken ct = default);

    /// <summary>Refused and Withdrawn groups are rejected. Returns the Holded account when one was created or
    /// linked by this call, else null.</summary>
    Task<WorkgroupMutationResult<ExpenseAccountRef?>> SetBudgetAsync(
        Guid workgroupId, WorkgroupBudgetSave save, CancellationToken ct = default);

    /// <summary>
    /// Links the group's optional email group by local part, or clears it with null or blank. Refused and Withdrawn
    /// groups are rejected, as is a group another workgroup already uses. Clearing leaves the Google group as it is.
    /// The value is true when something outside Workgroups already uses the address: it saves anyway, and Google stops
    /// syncing that group until only one thing uses it.
    /// </summary>
    Task<WorkgroupMutationResult<bool>> SetGoogleGroupAsync(
        Guid workgroupId, string? prefix, CancellationToken ct = default);

    /// <summary>Active group-6 accounts from the Holded mirror; empty when the mirror is unavailable.</summary>
    Task<IReadOnlyList<HoldedChartAccountInfo>> ListExpenseAccountsAsync(CancellationToken ct = default);

    /// <summary>The Board's written reply to a delivered document.</summary>
    Task<WorkgroupMutationResult> RecordDispositionAsync(
        Guid documentId,
        WorkgroupDisposition disposition,
        string note,
        CancellationToken ct = default);

    /// <summary>Null when unset.</summary>
    Task<string?> GetRootDriveFolderIdAsync(CancellationToken ct = default);

    Task<WorkgroupMutationResult> SetRootDriveFolderIdAsync(string folderId, CancellationToken ct = default);

    /// <summary>Audits overdue applications and nudges coordinators: never changes group status.</summary>
    Task RunDailyRhythmAsync(CancellationToken ct = default);

    // On the interface so the caching decorator, which must invalidate on erasure and merge, reaches the inner.
    Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct);

    Task EraseForUserAsync(Guid userId, CancellationToken ct);

    Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct);
}

/// <summary>Expected mutation refusal, localized only by the caller.</summary>
internal record WorkgroupMutationResult(WorkgroupRefusal? Refusal = null);

/// <summary>Mutation result carrying a created id or resolved account on success.</summary>
internal sealed record WorkgroupMutationResult<T>(T? Value = default, WorkgroupRefusal? Refusal = null)
    : WorkgroupMutationResult(Refusal);

/// <summary>Resource key/arguments, or literal operator-only text when IsOperatorMessage is set.</summary>
internal sealed record WorkgroupRefusal(string Key, params object[] Args)
{
    public bool IsOperatorMessage { get; init; }
}
