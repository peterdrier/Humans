using Humans.Email.Contracts;
using Humans.Base.Interfaces;
using Humans.Governance.Services.Dtos;

namespace Humans.Governance.Services;

/// <summary>
/// <strong>The embargo is enforced here, not in the controllers.</strong> Only
/// <see cref="GetResultsAsync"/> and <see cref="PeekAsync"/>
/// return anything derived from ballot content; a third is a change to the association's voting
/// guarantees, not a refactor.
/// </summary>
/// <remarks>
/// Every read and write first settles the vote: one past <c>ClosesAt</c> is closed before the
/// caller is served, so the hourly sweep is a backstop.
/// </remarks>
internal interface IAssemblyVoteService : IApplicationService
{
    /// <summary>Read-only projection for the bell. Never settles votes or exposes ballot choices.</summary>
    Task<IReadOnlyList<Guid>> GetOutstandingVotesAsync(Guid userId, CancellationToken ct);

    /// <summary>
    /// Every non-draft vote, without display ordering, as seen by <paramref name="userId"/>. Every logged-in member
    /// sees every vote; roster membership only changes whether they can cast.
    /// </summary>
    Task<IReadOnlyList<AssemblyVoteListItem>> GetVotesForMemberAsync(
        Guid userId, CancellationToken ct = default);

    /// <summary>
    /// One vote as seen by <paramref name="userId"/>: text, link, participation counts, and
    /// — for roster members — their own ballot and its history. Never a tally.
    /// </summary>
    Task<AssemblyVoteDetail?> GetVoteForMemberAsync(
        Guid voteId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Casts or changes <paramref name="userId"/>'s ballot. Rejects a submitter who is not
    /// on the roster, a vote that is not open, and a malformed ballot; on success appends a
    /// history row and writes an audit entry that names the voter but not the choice.
    /// </summary>
    Task<BallotSubmissionOutcome> CastBallotAsync(
        Guid voteId,
        Guid userId,
        Domain.AssemblyBallotChoice choice,
        IReadOnlyList<string>? ranking,
        CancellationToken ct = default);

    /// <summary>
    /// The totals of a closed vote, the same for every viewer: no one's ballot, not even the
    /// viewer's own. Null while the vote is open; the embargo applies to Board and Admin too.
    /// </summary>
    Task<AssemblyVoteResultsView?> GetResultsAsync(Guid voteId, CancellationToken ct = default);

    /// <summary>Every vote in every state, for the admin list.</summary>
    Task<IReadOnlyList<AssemblyVoteListItem>> GetAllForAdminAsync(CancellationToken ct = default);

    /// <summary>The authored content of a draft, for the edit form.</summary>
    Task<AssemblyVoteDraft?> GetDraftAsync(Guid voteId, CancellationToken ct = default);

    /// <summary>
    /// Creates a draft. Returns its id, or a null id with why the draft was rejected
    /// (<see cref="AssemblyVoteActionResult.Invalid"/>, <see cref="AssemblyVoteActionResult.ChainLocked"/>, or
    /// <see cref="AssemblyVoteActionResult.WrongState"/> when its assembly's voting has opened).
    /// </summary>
    Task<(Guid? VoteId, AssemblyVoteActionResult Result)> CreateDraftAsync(
        AssemblyVoteDraft draft, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Why a draft would be refused as <see cref="AssemblyVoteActionResult.Invalid"/>, in words for the form; null when it is valid.</summary>
    Task<string?> FindDraftProblemAsync(AssemblyVoteDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Replaces a draft's authored content. Draft-only: content is immutable once the vote
    /// is Open. Moving it onto an
    /// assembly whose voting has opened is <see cref="AssemblyVoteActionResult.WrongState"/>.
    /// </summary>
    Task<AssemblyVoteActionResult> UpdateDraftAsync(
        Guid voteId, AssemblyVoteDraft draft, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Machine-translates the draft's blank cultures from its <c>OfficialCulture</c>; authored text
    /// is never overwritten. Draft-only: translating a motion mid-vote would change what members read.
    /// </summary>
    /// <returns>How many blanks were filled; 0 when there was nothing to fill.</returns>
    Task<int> PreFillTranslationsAsync(
        Guid voteId, IReadOnlyList<string> targetCultures, Guid actorUserId,
        CancellationToken ct = default);

    /// <summary>Deletes a draft. Never permitted once the vote has opened.</summary>
    Task<AssemblyVoteActionResult> DeleteDraftAsync(
        Guid voteId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Opens a draft: snapshots the roster (active Asociados and Board role holders as
    /// official, the configured indicative audience alongside), emails everyone on it,
    /// raises the in-app notification, and audits with the roster counts. On
    /// <see cref="AssemblyVoteActionResult.ChainWaiting"/>, <c>EarlierItem</c> names the earlier
    /// ranked draft to open first, in its official culture.
    /// </summary>
    Task<(AssemblyVoteActionResult Result, string? EarlierItem)> OpenAsync(
        Guid voteId, Guid adminUserId, CancellationToken ct = default);

    /// <summary>Closes an open vote now, computing and storing the result. Terminal.</summary>
    Task<AssemblyVoteActionResult> StopAsync(
        Guid voteId, Guid adminUserId, CancellationToken ct = default);

    /// <summary>
    /// TEMPORARY (December 2026 test GA): changes how many seats an open election fills.
    /// Ballots store rankings only and seats are read at counting time, so ballots already cast
    /// stay valid and count toward the new number. Remove once the seat count is clear on entry.
    /// </summary>
    Task<AssemblyVoteActionResult> ChangeSeatsAsync(
        Guid voteId, int seats, Guid adminUserId, CancellationToken ct = default);

    /// <summary>
    /// Cancels an open vote with a required reason: ballots are retained for the record, no
    /// result is computed, and the roster is emailed. Terminal. This is the exit for an
    /// assembly that refuses electronic voting (statutes Art. 8.2).
    /// </summary>
    Task<AssemblyVoteActionResult> CancelAsync(
        Guid voteId, string reason, Guid adminUserId, CancellationToken ct = default);

    /// <summary>
    /// The live tally of an open vote, with the audit entry and peek row written in the same unit
    /// of work. <c>Recorded</c> is false when the vote had already closed, so the caller can send
    /// the reader to the results page instead.
    /// </summary>
    Task<(AssemblyVoteResult? Result, AssemblyElections? Elections, bool Recorded)> PeekAsync(
        Guid voteId, Guid adminUserId, CancellationToken ct = default);

    /// <summary>
    /// The hourly sweep: closes votes whose deadline has passed and sends the T-24h
    /// reminder to roster members who have not voted. Returns how many votes it closed.
    /// </summary>
    Task<int> RunSweepAsync(CancellationToken ct = default);

    /// <summary>
    /// Every General Assembly with its agenda size, for the admin list, the vote form and the calendar feed.
    /// Read-only: it settles no lapsed vote.
    /// </summary>
    Task<IReadOnlyList<GeneralAssemblyListItem>> GetAssembliesAsync(CancellationToken ct = default);

    /// <summary>
    /// The assembly and its agenda items in order, drafts included and read-only. Null when it does
    /// not exist, or for a member before it is announced; Board and Admin always see it.
    /// </summary>
    Task<GeneralAssemblyAgenda?> GetAgendaAsync(
        Guid assemblyId, bool viewerIsBoardOrAdmin, CancellationToken ct = default);

    /// <summary>
    /// Every assembly still to start, or with an item still open for voting, that the viewer may see
    /// (see <see cref="GetAgendaAsync"/>), soonest first.
    /// </summary>
    Task<IReadOnlyList<GeneralAssemblyAgenda>> GetUpcomingAgendasAsync(bool viewerIsBoardOrAdmin, CancellationToken ct = default);

    /// <summary>
    /// Every assembly <see cref="GetUpcomingAgendasAsync"/> no longer lists (started, no item open) that the
    /// viewer may see, newest first.
    /// </summary>
    Task<IReadOnlyList<PastAssembly>> GetPastAssembliesAsync(bool viewerIsBoardOrAdmin, CancellationToken ct = default);

    /// <summary>
    /// An assembly's agenda with the totals of every closed item (see <see cref="GetResultsAsync"/>); open,
    /// draft and cancelled items carry none. Null as for <see cref="GetAgendaAsync"/>.
    /// </summary>
    Task<AssemblyResults?> GetAssemblyResultsAsync(
        Guid assemblyId, bool viewerIsBoardOrAdmin, CancellationToken ct = default);

    /// <summary>The authored content of an assembly, for the edit form.</summary>
    Task<GeneralAssemblyDraft?> GetAssemblyDraftAsync(Guid assemblyId, CancellationToken ct = default);

    /// <summary>Creates an assembly, audited. Null when the draft is rejected as invalid.</summary>
    Task<Guid?> CreateAssemblyAsync(
        GeneralAssemblyDraft draft, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Replaces an assembly's content, audited, and moves its draft items' acta date with it.
    /// Allowed after the announcement too; once voting opens the start time is fixed
    /// (<see cref="AssemblyVoteActionResult.WrongState"/>).
    /// </summary>
    Task<AssemblyVoteActionResult> UpdateAssemblyAsync(
        Guid assemblyId, GeneralAssemblyDraft draft, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Deletes an assembly whose agenda is empty, audited; <c>WrongState</c> while it has items.</summary>
    Task<AssemblyVoteActionResult> DeleteAssemblyAsync(
        Guid assemblyId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Machine-translates the intro's blank cultures; authored text is never overwritten.</summary>
    /// <returns>How many blanks were filled.</returns>
    Task<int> PreFillAssemblyTranslationsAsync(
        Guid assemblyId, IReadOnlyList<string> targetCultures, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// The announcement exactly as <paramref name="userId"/> would get it, in their language. Sends
    /// and publishes nothing. Null when the assembly is gone or the member has no address.
    /// </summary>
    Task<EmailMessage?> GetAnnouncementAsync(Guid assemblyId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Mails <see cref="GetAnnouncementAsync"/> to that one member and returns the address. The
    /// agenda stays unpublished, and a later Announce still mails them.
    /// </summary>
    Task<string?> MailAnnouncementToAsync(Guid assemblyId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Publishes the agenda to members (first press only) and emails it to the Asociados and Board plus
    /// <paramref name="audience"/>, each in their language, then audits the send. A repeat press
    /// re-mails only those who have not had this exact text. Refused once voting has opened
    /// (<see cref="AssemblyVoteActionResult.WrongState"/>).
    /// </summary>
    Task<(AssemblyVoteActionResult Result, int Recipients)> AnnounceAsync(
        Guid assemblyId, Domain.IndicativeAudience audience, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// The voting-opened email as <paramref name="userId"/> would get it, listing every draft and open
    /// item as an official voter, for a preview. Sends nothing. Null when the assembly is gone or the
    /// member has no address.
    /// </summary>
    Task<EmailMessage?> GetVotingOpenedAsync(Guid assemblyId, Guid userId, CancellationToken ct = default);

    /// <summary>Mails <see cref="GetVotingOpenedAsync"/> to that one member and returns the address. Nothing opens.</summary>
    Task<string?> MailVotingOpenedToAsync(Guid assemblyId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Opens the assembly's draft items in agenda order through <see cref="OpenAsync"/>, stopping at the
    /// first refusal (items opened before it stay open), then emails each member of their rosters once
    /// for all the items just opened; with <paramref name="mailBoardOnly"/> only the Board members on
    /// them. Agenda items never mail their own opening. An unannounced assembly is published first,
    /// so its electorate gets one email instead of two; Board only refuses it (NotAnnounced).
    /// </summary>
    Task<(AssemblyVoteActionResult Result, string? RefusedItem, string? EarlierItem, int Opened)> OpenAgendaAsync(
        Guid assemblyId, bool mailBoardOnly, Guid adminUserId, CancellationToken ct = default);

    /// <summary>
    /// Emails the whole electorate of the assembly's open items that voting is open, after a
    /// Board-only opening; nobody already sent this exact text is mailed again. WrongState when no
    /// item is open.
    /// </summary>
    Task<(AssemblyVoteActionResult Result, int Recipients)> MailAgendaOpenedAsync(
        Guid assemblyId, Guid adminUserId, CancellationToken ct = default);

    /// <summary>Stops every open item of the assembly through <see cref="StopAsync"/>; returns how many it stopped.</summary>
    Task<(AssemblyVoteActionResult Result, int Stopped)> StopAgendaAsync(
        Guid assemblyId, Guid adminUserId, CancellationToken ct = default);

    /// <summary>
    /// How many ballots of the assembly still hold a choice, and when shredding them unlocks; null when the
    /// assembly does not exist.
    /// </summary>
    Task<BallotShred?> GetBallotShredAsync(Guid assemblyId, CancellationToken ct = default);

    /// <summary>
    /// Empties every ballot of the assembly's closed and cancelled items, keeping who voted, and audits each item.
    /// WrongState before it unlocks (see <see cref="GetBallotShredAsync"/>); returns how many ballots it emptied.
    /// </summary>
    Task<(AssemblyVoteActionResult Result, int Shredded)> ShredBallotsAsync(
        Guid assemblyId, CancellationToken ct = default);
}
