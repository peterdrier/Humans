using Humans.Governance.Data;
using Humans.Governance.Domain;
using NodaTime;

namespace Humans.Governance.Services.Dtos;

/// <summary>
/// One vote as it appears in a member's list. Carries participation counts but never a
/// tally, so the same shape serves an open vote and a closed one.
/// </summary>
internal sealed record AssemblyVoteListItem(
    Guid Id,
    string Title,
    AssemblyVoteStatus Status,
    AssemblyVoteKind Kind,
    Instant ClosesAt,
    Instant? ClosedAt,
    bool IsOnRoster,
    bool IsOfficial,
    bool HasBallot,
    AssemblyVoteParticipation Participation,
    Guid? GeneralAssemblyId = null,
    int? AgendaOrder = null);

/// <summary>
/// A vote as shown on its own page; only the ballot-form fields differ by roster membership.
/// </summary>
/// <remarks>
/// <paramref name="CanCastBallot"/> is true only when the viewer is on the roster and the vote
/// still accepts ballots; the controller shows the form on this alone.
/// </remarks>
internal sealed record AssemblyVoteDetail(
    Guid Id,
    string Title,
    string OfficialText,
    string OfficialCulture,
    bool IsTranslation,
    string? InfoUrl,
    AssemblyVoteKind Kind,
    RequiredMajority RequiredMajority,
    AssemblyVoteStatus Status,
    Instant ClosesAt,
    Instant? ClosedAt,
    string? CancelReason,
    bool IsOnRoster,
    bool IsOfficial,
    bool CanCastBallot,
    IReadOnlyList<AssemblyVoteOptionView> Options,
    AssemblyBallotView? OwnBallot,
    AssemblyVoteParticipation Participation,
    Guid? GeneralAssemblyId = null,
    int? Seats = null);

/// <summary>
/// One authored option, resolved to the viewer's culture; <paramref name="UserId"/> is the linked
/// member and <paramref name="Url"/> the candidate's own page, if any.
/// </summary>
internal sealed record AssemblyVoteOptionView(string Key, string Label, int Order, Guid? UserId = null, string? Url = null);

/// <summary>A member's own ballot, with the full revision history they are entitled to see.</summary>
internal sealed record AssemblyBallotView(
    AssemblyBallotChoice Choice,
    IReadOnlyList<string>? Ranking,
    int Revision,
    Instant UpdatedAt,
    IReadOnlyList<AssemblyBallotRevisionView> History);

/// <summary>One recorded revision of a ballot.</summary>
internal sealed record AssemblyBallotRevisionView(
    int Revision,
    AssemblyBallotChoice Choice,
    IReadOnlyList<string>? Ranking,
    Instant RecordedAt);

/// <summary>
/// The results page after close: the stored result, who peeked early, the acta block the
/// Secretary pastes into the minutes, and — only where disclosure allows — the individual
/// ballots.
/// </summary>
internal sealed record AssemblyVoteResultsView(
    AssemblyVoteDetail Vote,
    AssemblyVoteResult Result,
    IReadOnlyList<AssemblyVotePeekView> Peeks,
    IReadOnlyList<AssemblyBallotDisclosureRow>? DisclosedBallots,
    string ActaText,
    AssemblyElections? Elections = null);

/// <summary>An Admin who looked at the tally before close. Always visible after close.</summary>
internal sealed record AssemblyVotePeekView(Guid AdminUserId, Instant PeekedAt);

/// <summary>
/// One member's ballot as disclosed after close. Reachable only by Board/Admin (audited) or,
/// when the vote's disclosure switch is on, by roster members.
/// </summary>
/// <remarks><paramref name="UserId"/> is null when erasure has anonymized the roster row.</remarks>
internal sealed record AssemblyBallotDisclosureRow(
    Guid? UserId,
    string DisplayName,
    bool IsOfficial,
    AssemblyBallotChoice Choice,
    IReadOnlyList<string>? Ranking,
    int Revision);

/// <summary>Authored content for a draft vote, as submitted by the Board.</summary>
/// <remarks>
/// With <paramref name="GeneralAssemblyId"/> set, the saved <c>AssemblyDate</c> comes from that
/// assembly and <paramref name="AssemblyDate"/> is ignored.
/// </remarks>
internal sealed record AssemblyVoteDraft(
    IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> OfficialText,
    string OfficialCulture,
    string? InfoUrl,
    AssemblyVoteKind Kind,
    RequiredMajority RequiredMajority,
    IndicativeAudience IndicativeAudience,
    BallotDisclosure BallotDisclosure,
    LocalDate? AssemblyDate,
    Instant ClosesAt,
    IReadOnlyList<AssemblyVoteDraftOption> Options,
    Guid? GeneralAssemblyId = null,
    int? AgendaOrder = null,
    int? Seats = null);

/// <summary>
/// One authored option on a draft; <paramref name="UserId"/> optionally links the member it is and
/// <paramref name="Url"/> the candidate's own page.
/// </summary>
internal sealed record AssemblyVoteDraftOption(
    string Key,
    int Order,
    IReadOnlyDictionary<string, string> Label,
    Guid? UserId = null,
    string? Url = null);

/// <summary>
/// Why a lifecycle action did or did not happen. The controller maps these to status codes;
/// the service never throws for an ordinary refusal.
/// </summary>
internal enum AssemblyVoteActionResult
{
    /// <summary>The action was applied.</summary>
    Ok = 0,

    /// <summary>No such vote.</summary>
    NotFound = 1,

    /// <summary>The vote is not in a state that allows this action.</summary>
    WrongState = 2,

    /// <summary>The action's own arguments were rejected.</summary>
    Invalid = 3,

    /// <summary>
    /// A ranked agenda item would come before a ranked item of its assembly that has already
    /// opened or closed. That item's result is fixed, and an earlier item would change it.
    /// </summary>
    ChainLocked = 4,

    /// <summary>
    /// A ranked agenda item cannot open with a blank agenda order, or one another ranked item of
    /// its assembly shares: the chain follows that order, so it must be explicit.
    /// </summary>
    ChainOrderUnclear = 5,

    /// <summary>
    /// A ranked agenda item cannot open while an earlier ranked item of its assembly is still a
    /// draft: once this one opened, that draft could never open before it.
    /// </summary>
    ChainWaiting = 6,

    /// <summary>
    /// One linked member stands under two keys across the ranked items of an assembly (or within
    /// one item). The count reads "same key = same person", so they would be counted as two.
    /// </summary>
    CandidateUnderTwoKeys = 7,

    /// <summary>
    /// One key is linked to two different members across the ranked items of an assembly, so the
    /// count would treat two people as one.
    /// </summary>
    KeyForTwoCandidates = 8,

    /// <summary>
    /// Voting on an assembly's agenda cannot open before the agenda is announced: the opening
    /// email links to the agenda page, which members cannot see until then.
    /// </summary>
    NotAnnounced = 9
}

/// <summary>The outcome of submitting a ballot.</summary>
internal enum BallotSubmissionOutcome
{
    /// <summary>Cast or changed; the history row and audit entry are written.</summary>
    Recorded = 0,

    /// <summary>No such vote.</summary>
    NotFound = 1,

    /// <summary>The submitter is not on this vote's roster, so they hold no ballot to cast.</summary>
    NotOnRoster = 2,

    /// <summary>The vote is not open, or its closing time has passed.</summary>
    VoteNotOpen = 3,

    /// <summary>The ballot itself was malformed — duplicate ranks, unknown option keys, wrong kind.</summary>
    InvalidBallot = 4
}
