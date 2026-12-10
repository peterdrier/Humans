using Humans.Surveys.Contracts;
using Humans.Base.Interfaces;
using Humans.Base.Enums;
using Humans.Surveys.Domain;
using NodaTime;

namespace Humans.Surveys.Services;

/// <summary>Authoring, approval, opening and closing, and the admin lists.</summary>
internal interface ISurveyService : IApplicationService
{
    Task<SurveyDetail?> GetForEditAsync(Guid surveyId, CancellationToken ct = default);

    /// <summary>Whether any draft or submitted answer has frozen counting-affecting ranked settings.</summary>
    Task<bool> HasSavedAnswersAsync(Guid surveyId, CancellationToken ct = default);

    /// <summary>Creates a Draft survey from the builder input; returns its id or an expected validation refusal.</summary>
    Task<SurveySaveResult> CreateAsync(SurveyEditInput input, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Replaces a survey's editable graph (questions/options reconciled by id), or returns an expected refusal. Validates branching.
    /// Surveys Admin/Admin may edit any survey; anyone else may edit only one they run (see
    /// <see cref="SubmitForApprovalAsync"/>). Moving a survey to a work group needs that group's run permission;
    /// taking it out of a group is Surveys Admin/Admin only. Sharing results changes only while Draft. <paramref name="changeSource"/>,
    /// when set, opens the audit entry, e.g. to say the change came from the wording check.
    /// </summary>
    Task<SurveySaveResult> UpdateAsync(
        Guid surveyId, SurveyEditInput input, SurveyViewer viewer, CancellationToken ct = default, string? changeSource = null);

    /// <summary>
    /// Machine-translates the survey's authored content (title, intro, thank-you, invitation copy,
    /// prompts, help, rating/option/Grid-row labels) from its default culture into every <paramref name="targetCultures"/>
    /// entry that is still blank — existing text is never overwritten. Returns the number of fields
    /// filled; 0 means nothing was missing.
    /// </summary>
    Task<int> PreFillTranslationsAsync(
        Guid surveyId, IReadOnlyList<string> targetCultures, SurveyViewer viewer, CancellationToken ct = default);

    /// <summary>
    /// Saves one language's translations, keyed by <see cref="SurveyText.Key"/>. A blank entry removes that
    /// translation, so the field falls back to the default language; keys not posted are left alone.
    /// </summary>
    Task<SurveySaveResult> SaveTranslationsAsync(
        Guid surveyId, string culture, IReadOnlyDictionary<string, string> texts, SurveyViewer viewer,
        CancellationToken ct = default);

    /// <summary>
    /// Opens a Draft or Closed survey (a closed Asociado vote cannot reopen); refuses PendingApproval, which only
    /// approval opens. Reopening clears an end date that has passed.
    /// </summary>
    Task<SurveyReviewResult> OpenAsync(Guid surveyId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Closes a Draft or Open survey by setting its end date to now; refuses PendingApproval.</summary>
    Task<SurveyReviewResult> CloseAsync(Guid surveyId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Survey list scoped to the viewer: Surveys Admin, Board and Admin see every survey; anyone else sees the surveys
    /// they made for no group, the surveys of the work groups they are in, and closed surveys that share their results.
    /// </summary>
    Task<IReadOnlyList<SurveyAdminSummary>> GetAdminSummariesAsync(SurveyViewer viewer, CancellationToken ct = default);

    /// <summary>Surveys awaiting Surveys Admin approval, as author id and submission time; the caller sorts and resolves names.</summary>
    Task<IReadOnlyList<SurveyPendingApprovalItem>> GetPendingApprovalQueueAsync(CancellationToken ct = default);

    /// <summary>
    /// The work groups <paramref name="userId"/> may make surveys for, by name, plus <paramref name="current"/> when
    /// the survey already belongs to a group outside that list.
    /// </summary>
    Task<IReadOnlyList<SurveyMadeForChoice>> GetMadeForChoicesAsync(
        Guid userId, Guid? current, CancellationToken ct = default);

    /// <summary>
    /// Transitions Draft → PendingApproval. Only the people running the survey may: its group's members, or its maker when it
    /// was made for no group. Enforced here as the state machine's source of truth.
    /// </summary>
    Task<SurveySubmitResult> SubmitForApprovalAsync(Guid surveyId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Transitions PendingApproval → Open and sends the invitation wave in the same step. Surveys Admin/Admin only, enforced here.</summary>
    Task<SurveyReviewResult> ApproveAsync(Guid surveyId, SurveyViewer viewer, CancellationToken ct = default);

    /// <summary>Transitions PendingApproval → Draft, recording the reviewer's note. Surveys Admin/Admin only, enforced here.</summary>
    Task<SurveyReviewResult> RejectAsync(Guid surveyId, SurveyViewer viewer, string note, CancellationToken ct = default);

    /// <summary>The current Human's official entry link for an Open survey: their unspent invitation, or the public slug fallback.</summary>
    Task<SurveyOfficialLink?> GetOfficialLinkAsync(
        Guid surveyId,
        Guid userId,
        CancellationToken ct = default);

    /// <summary>
    /// Answerable surveys the Human has an incomplete invitation or public-link participation for, each
    /// with their entry link and the title in <paramref name="culture"/>.
    /// </summary>
    Task<IReadOnlyList<SurveyToAnswer>> GetUnansweredAsync(
        Guid userId, string culture, CancellationToken ct = default);

    /// <summary>
    /// Strikes ranked options from the count of a Closed survey. Rewrites no stored ballot;
    /// audit-logged as a survey update.
    /// </summary>
    Task<SurveySaveResult> SetRankedAvailabilityAsync(
        Guid surveyId,
        Guid questionId,
        IReadOnlyList<string> unavailableValues,
        SurveyViewer viewer,
        CancellationToken ct = default);
}

/// <summary>Invitation emails: audience preview, send, per-recipient status and reminders.</summary>
internal interface ISurveyInvitations : IApplicationService
{
    /// <summary>
    /// The one-time 7-day reminder to every invitee who has not completed. Returns how many were sent. An invitee
    /// already reminded is skipped. Per-invitation failures are reported together after the sweep and partial-result audit.
    /// </summary>
    Task<int> SendDueRemindersAsync(CancellationToken ct = default);

    /// <summary>
    /// Resolves the survey's audience and returns the number of net-new recipients who would receive
    /// an invitation on the next send; 0 if there is no configured audience or everyone is invited.
    /// </summary>
    Task<int> PreviewAudienceCountAsync(Guid surveyId, CancellationToken ct = default);

    /// <summary>
    /// Sends the invitation wave: resolves the audience, creates invitations for net-new recipients
    /// (idempotent — already-invited users are skipped, sends never revoke), and queues each email.
    /// Returns a refusal before writes unless the survey is Open with a valid audience.
    /// </summary>
    Task<SendResult> SendInvitesAsync(Guid surveyId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Per-invite delivery/participation status for the admin Send page, with display names stitched in. Unsorted — caller sorts.</summary>
    Task<IReadOnlyList<SurveyInviteStatus>> GetInviteStatusesAsync(Guid surveyId, CancellationToken ct = default);
}

/// <summary>Answering a survey: starts, drafts, the wizard and submission.</summary>
internal interface ISurveyResponses : IApplicationService
{
    /// <summary>
    /// Resolves a tokenised invite link into the answering context (survey definition + any resumable
    /// Identified draft), or the one reason it cannot.
    /// </summary>
    Task<SurveyAnswerLink> ResolveAnswerContextAsync(string token, CancellationToken ct = default);

    /// <summary>
    /// Starts an invited respondent from the intro: marks the invitation <c>Started</c> and, for Identified,
    /// creates (or, idempotently, returns the existing) in-progress draft. Identified is the only resumable
    /// tier. Returns the draft response id, or null for the other tiers.
    /// </summary>
    Task<Guid?> StartInvitedAsync(
        Guid surveyId,
        Guid invitationId,
        Guid userId,
        ResponseAnonymity anonymity,
        string culture,
        CancellationToken ct = default);

    /// <summary>
    /// Resolves a shareable slug into the answering context (survey id + reused definition) and the
    /// current Human's access outcome, or null when no survey owns that slug or the slug is blank.
    /// Anonymous-enabled surveys allow everyone; identified surveys require a logged-in Human who
    /// currently belongs to the configured audience (or any logged-in Human when no audience is set).
    /// The slug is normalised before lookup.
    /// </summary>
    Task<SurveyPublicContext?> ResolvePublicContextAsync(
        string slug,
        Guid? userId,
        CancellationToken ct = default);

    /// <summary>
    /// Starts a public-link respondent from the intro and counts the start on the survey. Identified and
    /// CompletionTracked need the logged-in <paramref name="userId"/>: they get or create the Human's
    /// per-survey participation ledger, and Identified also creates/resumes its draft. Returns null, counting
    /// nothing, when that participation is already complete.
    /// </summary>
    Task<SurveyPublicStart?> StartPublicAsync(
        Guid surveyId,
        Guid? userId,
        ResponseAnonymity anonymity,
        string culture,
        CancellationToken ct = default);

    /// <summary>
    /// Replaces the answers on an in-progress Identified draft (per-page autosave), together with the
    /// current entry path and culture. The draft's <c>SubmittedAt</c> stays null. Branching is not
    /// re-applied here — final submit is authoritative.
    /// </summary>
    Task SaveDraftAnswersAsync(
        Guid draftResponseId,
        IReadOnlyList<SurveyAnswerInput> answers,
        SurveyInputMethod inputMethod,
        string culture,
        CancellationToken ct = default);

    /// <summary>Rechecks response access and resolves the visible page graph without writing response data.</summary>
    Task<SurveyWizardContext> GetWizardContextAsync(SurveyWizardState state, CancellationToken ct = default);

    /// <summary>
    /// Advances the answering wizard one step from a posted page: captures the page's visible answers
    /// into <paramref name="state"/>, autosaves Identified drafts, validates required-visible questions, then navigates
    /// back/next — or submits when no visible page remains. Mutates <paramref name="state"/>
    /// (answers, <c>CurrentPage</c>); the caller persists it per the outcome.
    /// </summary>
    Task<SurveyWizardAdvanceResult> AdvanceWizardAsync(
        SurveyWizardState state, int page, bool back, IReadOnlyList<SurveyAnswerInput> postedAnswers,
        CancellationToken ct = default);
}

/// <summary>Read-only analysis; <see cref="ISurveyAnalysisRead"/> is the part other sections use.</summary>
internal interface ISurveyResults : ISurveyAnalysisRead
{
    /// <summary>
    /// Results for one anonymity scope, or null if not found. While an Asociado vote is Open the
    /// result is participation-only (<c>IsEmbargoed</c>); after close it carries unattributed ballots.
    /// </summary>
    Task<SurveyScopedResults?> GetScopedResultsAsync(
        Guid surveyId,
        SurveyResultsScope scope,
        CancellationToken ct = default);

    /// <summary>
    /// The results a closed survey shares with the app: counts and averages only, with no written answers, comments,
    /// respondents or ballots. Null unless the survey exists, is closed and shares its results.
    /// </summary>
    Task<SurveyScopedResults?> GetSharedResultsAsync(Guid surveyId, CancellationToken ct = default);
}

internal sealed record SurveyOfficialLink(string? InvitationToken, string? PublicSlug);

internal sealed record SurveyToAnswer(Guid SurveyId, string Title, SurveyOfficialLink Link);

internal sealed record SurveyScopedResults(
    SurveyResultsView Results,
    int SelectedResponseCount,
    SurveyResultsScope Scope,
    bool IsEmbargoed = false,
    IReadOnlyDictionary<Guid, RankedQuestionResult>? RankedQuestions = null,
    bool IsAsociadoVote = false,
    IReadOnlyList<UnattributedBallotDetail>? UnattributedBallots = null,
    bool IsShared = false);

/// <summary>
/// One ballot whose answers may be inspected after an Asociado vote closes, without exposing
/// a respondent identity, participation id, response id, or submission timestamp.
/// </summary>
internal sealed record UnattributedBallotDetail(IReadOnlyList<RespondentAnswer> Answers);

internal sealed record RankedQuestionResult(
    IReadOnlyList<RankedCandidateResult> Candidates,
    RankedMethodResult OriginalOfficialResult,
    RankedMethodResult CurrentOfficialResult,
    IReadOnlyList<RankedMethodResult> Methods,
    IReadOnlyList<PairwiseContest> Pairwise,
    IReadOnlyList<string> OriginalPreferenceCycle,
    IReadOnlyList<string> CurrentPreferenceCycle);

internal sealed record RankedCandidateResult(
    string Value,
    string Label,
    bool IsAvailable,
    int RejectionCount,
    double RejectionPercent);
internal sealed record RankedMethodResult(string MethodKey, string? WinnerValue, string? WinnerLabel, bool TieBreakUsed);

internal enum SurveyResultsScope
{
    Combined,
    Unique,
    Anonymous,
}

/// <summary>
/// <c>CreatedByUserId</c> has no default: <c>Guid.Empty</c> is this section's "nobody", and a forgotten argument
/// would hand the authorization handler an authorless survey, which it denies to its author on every operation.
/// </summary>
internal sealed record SurveyDetail(
    Guid Id,
    SurveyStatus Status,
    SurveyEditInput Editable,
    Guid CreatedByUserId,
    string? RejectionNote = null);

/// <summary>
/// The current viewer for author-scoped survey visibility: Surveys Admin, Board and Admin see every survey; only
/// Surveys Admin and Admin change surveys they did not author.
/// </summary>
internal readonly record struct SurveyViewer(Guid UserId, bool SeesEverySurvey, bool ManagesEverySurvey);

/// <summary>
/// One row of the survey list. <see cref="Status"/> is the effective status (a passed end date reads Closed).
/// <see cref="CanRun"/> and <see cref="CanReadResults"/> are the viewer's own rights on the row; <see cref="MadeFor"/>
/// is the work group's name, or null for a survey made for no group.
/// </summary>
internal sealed record SurveyAdminSummary(
    Guid Id,
    string Title,
    SurveyStatus Status,
    int InvitedCount,
    int ResponseCount,
    Guid CreatedByUserId,
    string? RejectionNote,
    bool AllowAnonymous,
    string? PublicSlug,
    string? MadeFor = null,
    bool CanRun = false,
    bool CanReadResults = false,
    bool ShareResults = false);

/// <summary>A work group the builder's "Made for" picker offers.</summary>
internal sealed record SurveyMadeForChoice(Guid Id, string Name);

internal sealed record SurveyPendingApprovalItem(
    Guid Id,
    string Title,
    Guid CreatedByUserId,
    Instant? SubmittedAt);

/// <summary>Everything the builder edits. Question/option <c>Id</c> null = new (assigned on save).</summary>
internal sealed record SurveyEditInput(
    LocalizedText Title,
    LocalizedText Intro,
    LocalizedText ThankYou,
    LocalizedText InvitationEmailSubject,
    LocalizedText InvitationEmailMessage,
    string DefaultCulture,
    bool AllowAnonymous,
    Instant? OpensAt,
    Instant? ClosesAt,
    SurveyAudienceType? AudienceType,
    Guid? AudienceTeamId,
    Instant? AudienceLoggedInSince,
    string? PublicSlug,
    IReadOnlyList<QuestionInput> Questions,
    bool IsAsociadoVote = false,
    Guid? MadeForId = null,
    bool ShareResults = false);

internal sealed record QuestionInput(
    Guid? Id,
    int PageNumber,
    int Order,
    SurveyQuestionType Type,
    LocalizedText Prompt,
    LocalizedText HelpText,
    bool IsRequired,
    int? RatingMin,
    int? RatingMax,
    LocalizedText RatingMinLabel,
    LocalizedText RatingMaxLabel,
    BranchCondition? ShowIf,
    IReadOnlyList<OptionInput> Options,
    GridSelectionMode? GridSelectionMode = null,
    IReadOnlyList<GridRowInput>? GridRows = null,
    IReadOnlyList<InformationImageInput>? InformationImages = null,
    RankedQuestionSettings? RankedSettings = null,
    IReadOnlyList<string>? RankedUnavailableOptionValues = null,
    SurveyCommentSettings? Comment = null);

/// <summary>One choice option in the builder graph. <c>Value</c> is the stable machine key.</summary>
internal sealed record OptionInput(
    Guid? Id,
    int Order,
    string Value,
    LocalizedText Label);

/// <summary>One Grid row in the builder graph. <c>Value</c> is the stable machine key.</summary>
internal sealed record GridRowInput(string Value, LocalizedText Label);

/// <summary>
/// One Information-item image. Existing persisted metadata is populated on reads; a new upload is
/// populated only for the duration of an authoring save.
/// </summary>
internal sealed record InformationImageInput(
    Guid? Id,
    LocalizedText Label,
    LocalizedText AltText,
    string? StoragePath = null,
    string? ContentType = null,
    string? FileName = null,
    SurveyImageUpload? Upload = null);

internal sealed record SurveyImageUpload(Stream Content, string ContentType, string FileName, long Length);

/// <summary>Processed invitations (new or reused), queued emails and failures, or a refusal before writes.</summary>
internal sealed record SendResult(int InvitationsProcessed, int EmailsQueued, int Failed, string? Refusal = null)
{
    public bool Succeeded => Refusal is null;
}

/// <summary>An expected review refusal, or a successful decision with optional invitation totals.</summary>
internal sealed record SurveyReviewResult(SendResult? Send = null, string? Refusal = null)
{
    public bool Succeeded => Refusal is null;
}

internal sealed record SurveyInviteStatus(
    Guid UserId,
    string Name,
    EmailOutboxStatus? EmailStatus,
    bool Completed,
    bool Started,
    Instant? SentAt,
    Instant? ReminderSentAt);

/// <summary>Why an invite link does not open the survey.</summary>
internal enum SurveyLinkFailure
{
    NoToken,
    Unreadable,
    Expired,
    InvitationNotFound,
    AlreadyAnswered,
    SurveyNotFound,
}

/// <summary>An invite link resolved: exactly one of <see cref="Context"/> and <see cref="Failure"/> is set.</summary>
internal sealed record SurveyAnswerLink(SurveyAnswerContext? Context, SurveyLinkFailure? Failure)
{
    public static SurveyAnswerLink Failed(SurveyLinkFailure failure) => new(null, failure);
}

/// <summary>
/// Everything the wizard entry needs for one invited person: the survey definition (reused
/// <see cref="SurveyDetail"/>), the invitee identity from the token's invitation, and any resumable
/// Identified draft. <see cref="DraftResponseId"/> is that in-progress Identified response, when one
/// response already exists for this invitee. A null <see cref="FixedAnonymity"/> leaves the representation
/// to the respondent; otherwise the service has selected the only permitted tier.
/// </summary>
internal sealed record SurveyAnswerContext(
    Guid SurveyId,
    Guid InvitationId,
    Guid UserId,
    SurveyDetail Definition,
    IReadOnlyList<SurveyDraftAnswer> DraftAnswers,
    Guid? DraftResponseId,
    bool IsEligible = true,
    bool IsAnswerable = true,
    ResponseAnonymity? FixedAnonymity = null)
{
    public bool HasResumableDraft => DraftResponseId is not null;
    public ResponseAnonymity ResumeAnonymity => FixedAnonymity ?? ResponseAnonymity.Identified;
    public Guid? ResumeDraftResponseId => ResumeAnonymity == ResponseAnonymity.Identified ? DraftResponseId : null;
}

/// <summary>
/// A survey resolved from its public slug: the survey id plus the reused editable definition
/// (<see cref="SurveyDetail"/>). A null <see cref="FixedAnonymity"/> requires a respondent choice at start.
/// </summary>
internal sealed record SurveyPublicContext(
    Guid SurveyId,
    SurveyDetail Definition,
    SurveyPublicAccess Access = SurveyPublicAccess.Allowed,
    bool IsAnswerable = true,
    ResponseAnonymity? FixedAnonymity = null,
    string IneligibleReason = "ineligible");

/// <summary>Service-owned access and branching facts for rendering a wizard page.</summary>
internal sealed record SurveyWizardContext(
    SurveyDetail? Definition,
    SurveyWizardOutcome? Refusal,
    int Page,
    IReadOnlyList<QuestionInput> Questions,
    IReadOnlyList<int> Pages)
{
    public string? ClosedReason => Refusal switch
    {
        SurveyWizardOutcome.NotFound => "survey-removed",
        SurveyWizardOutcome.Closed => "closed",
        SurveyWizardOutcome.Ineligible => "ineligible-asociado",
        _ => Questions.Count == 0 ? "empty" : null,
    };
}

internal enum SurveyPublicAccess
{
    Allowed,
    AuthenticationRequired,
    Ineligible,
}

/// <summary>
/// A public-link start result. <c>ParticipationId</c> is the existing or newly-created survey/user ledger
/// row, absent for Anonymous; <c>DraftResponseId</c> is present only for Identified.
/// <c>DraftAnswers</c> restores an existing Identified public draft into the wizard session.
/// </summary>
internal sealed record SurveyPublicStart(
    Guid? ParticipationId,
    Guid? DraftResponseId,
    IReadOnlyList<SurveyDraftAnswer> DraftAnswers);

internal sealed record SurveyDraftAnswer(
    Guid QuestionId,
    IReadOnlyList<string> SelectedOptionValues,
    string? TextValue,
    int? RatingValue,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? GridSelections = null,
    RankedAnswer? RankedValue = null);

/// <summary>
/// A finalised wizard submission. Identity columns (<c>UserId</c>/<c>InvitationId</c>) are written on
/// the response ONLY for <see cref="ResponseAnonymity.Identified"/>; CompletionTracked still flips the
/// invitation's <c>Completed</c> flag (via <c>InvitationId</c>) but stores no link on the response;
/// Anonymous leaves the invitation untouched. <c>DraftResponseId</c> is set only when resuming an
/// Identified draft. <see cref="InputMethod"/> lets the public-slug path reuse submit.
/// </summary>
internal sealed record SurveySubmission(
    Guid SurveyId,
    Guid? InvitationId,
    Guid? UserId,
    Guid? DraftResponseId,
    ResponseAnonymity Anonymity,
    SurveyInputMethod InputMethod,
    string Culture,
    IReadOnlyList<SurveyAnswerInput> Answers);

internal sealed record SurveyAnswerInput(
    Guid QuestionId,
    IReadOnlyList<string> SelectedOptionValues,
    string? TextValue,
    int? RatingValue,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? GridSelections = null,
    RankedAnswer? RankedValue = null);

/// <summary>
/// Per-session state of the answering wizard. The Web layer JSON-serialises it into the HTTP session
/// and hands it to <see cref="ISurveyResponses.AdvanceWizardAsync"/>, which owns all flow decisions.
/// Answers are keyed by <c>QuestionId.ToString()</c> (Guid object keys don't round-trip through JSON
/// cleanly; string keys do).
/// </summary>
internal sealed class SurveyWizardState
{
    public Guid SurveyId { get; set; }
    public Guid? InvitationId { get; set; }   // invite or tracked-public participation row (drives Completed)
    public Guid? UserId { get; set; }          // tracked respondent; the RESPONSE columns are written only for Identified (see submit)
    public Guid? DraftResponseId { get; set; } // Identified draft only (set by StartInvitedAsync or StartPublicAsync)
    public ResponseAnonymity Anonymity { get; set; }
    public SurveyInputMethod InputMethod { get; set; } = SurveyInputMethod.UserSpecificLink;
    public string Culture { get; set; } = "en";
    public int CurrentPage { get; set; }
    public Dictionary<string, SurveyWizardAnswer> Answers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Fully Anonymous public state may continue without a principal. Tracked public state belongs
    /// only to the same currently authenticated Human who created it.
    /// </summary>
    public bool IsPubliclyAccessibleBy(Guid? currentUserId)
        => Anonymity == ResponseAnonymity.Anonymous
           || (UserId is not null && UserId == currentUserId);
}

internal sealed class SurveyWizardAnswer
{
    public List<string> SelectedOptionValues { get; set; } = [];
    public Dictionary<string, List<string>> GridSelections { get; set; } = new(StringComparer.Ordinal);
    public RankedAnswer? RankedValue { get; set; }
    public string? TextValue { get; set; }
    public int? RatingValue { get; set; }
}

/// <summary>Where one wizard advance landed. <c>ValidationFailed</c> carries question-level validation details.</summary>
internal enum SurveyWizardOutcome
{
    /// <summary>The survey no longer exists (treat as an invalid link).</summary>
    NotFound,

    /// <summary>The survey is not Open or is outside its answer window.</summary>
    Closed,

    /// <summary>The Human no longer holds active, approved Asociado voting rights.</summary>
    Ineligible,

    /// <summary>One or more visible answers are missing or invalid; the state stays on the relevant page.</summary>
    ValidationFailed,

    /// <summary>Moved to the previous/next visible page (<c>state.CurrentPage</c> updated).</summary>
    Navigated,

    /// <summary>No visible page remained — the response was submitted.</summary>
    Submitted,
}

/// <summary>Outcome of one wizard advance. Validation collections are empty except on <see cref="SurveyWizardOutcome.ValidationFailed"/>.</summary>
internal sealed record SurveyWizardAdvanceResult(
    SurveyWizardOutcome Outcome,
    IReadOnlyList<Guid> MissingRequired,
    IReadOnlyList<Guid>? InvalidAnswers = null);

internal sealed record SurveySubmitResult(bool Succeeded, string? ErrorKey = null);

/// <summary>An expected authoring refusal, with UI arguments kept separate from diagnostics.</summary>
internal sealed record SurveyAuthoringError(string? Key, string DiagnosticMessage, params object[] Args);

/// <summary>A committed survey id, or an expected refusal before persistence.</summary>
internal sealed record SurveySaveResult(Guid? SurveyId = null, SurveyAuthoringError? Error = null)
{
    public bool Succeeded => SurveyId is not null;

    public void RequireSuccess()
    {
        if (!Succeeded) throw new InvalidOperationException(Error?.DiagnosticMessage ?? "Survey save failed.");
    }
}
