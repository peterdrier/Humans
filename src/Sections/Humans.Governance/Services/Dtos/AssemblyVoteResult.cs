using System.Text.Json.Serialization;
using NodaTime;

namespace Humans.Governance.Services.Dtos;

/// <summary>
/// The outcome of an assembly vote, computed once at close and stored on the vote as
/// <c>ResultJson</c>. What is stored never changes: yes/no tallies, and for a ranked vote its
/// for/against and pair counts. Who a ranked vote elects is not stored; every read works it out
/// from those counts, so a change to <see cref="AssemblyVoteCounting.Elect"/> would change it.
/// </summary>
/// <param name="Official">The binding result: Asociados and Board members only.</param>
/// <param name="Indicative">
/// The wider community's separate, advisory result. Null when the vote had no indicative
/// audience. Never merged into <paramref name="Official"/>.
/// </param>
/// <param name="Method">The counting method, named on the page so members can check it by hand.</param>
/// <param name="ComputedAt">When the result was computed.</param>
[method: JsonConstructor]
internal sealed record AssemblyVoteResult(
    AssemblyVoteAudienceResult Official,
    AssemblyVoteAudienceResult? Indicative,
    AssemblyVoteMethod Method,
    Instant ComputedAt);

/// <summary>One audience's tally. The same shape for official and indicative ballots.</summary>
/// <param name="RosterSize">How many people this audience's roster held.</param>
/// <param name="BallotsCast">How many of them cast a ballot.</param>
/// <param name="YesNo">The for/against/abstain counts; null on a RankedChoice vote.</param>
/// <param name="Rounds">The instant-runoff rounds of a result stored before ranked pairs; else null.</param>
/// <param name="WinnerKey">The instant-runoff winner of a result stored before ranked pairs; else null.</param>
/// <param name="Verdict">
/// The outcome. A tie is reported, never resolved. On a ranked-pairs result it is the vote counted
/// on its own: Tie when seats are tied, Failed when nobody is elected, otherwise Passed. Who is
/// elected depends on the earlier items of its assembly, so pages read
/// <see cref="AssemblyVoteCounting.ElectInChain"/>, never this.
/// </param>
/// <param name="Notes">
/// Tie-break steps actually applied, in the order applied, so the page can disclose how a
/// close elimination was decided. Structured, not prose: the results page is member-facing
/// and renders these in the viewer's culture.
/// </param>
/// <param name="Pairs">A ranked vote's pair counts, every pair of its options; null otherwise.</param>
/// <param name="Abstained">How many of the cast ballots abstained on a ranked vote; null otherwise.</param>
/// <param name="Support">
/// A ranked vote's for and against counts per option, which decide who has a majority; null
/// otherwise.
/// </param>
[method: JsonConstructor]
internal sealed record AssemblyVoteAudienceResult(
    int RosterSize,
    int BallotsCast,
    YesNoTally? YesNo,
    IReadOnlyList<InstantRunoffRound>? Rounds,
    string? WinnerKey,
    AssemblyVoteVerdict Verdict,
    IReadOnlyList<AssemblyVoteNote> Notes,
    IReadOnlyList<PairCount>? Pairs = null,
    int? Abstained = null,
    IReadOnlyList<CandidateSupport>? Support = null);

/// <summary>How many ballots put <paramref name="First"/> above <paramref name="Second"/>, and the reverse.</summary>
[method: JsonConstructor]
internal sealed record PairCount(string First, string Second, int PreferFirst, int PreferSecond);

/// <summary>
/// Ranked ballots that rank <paramref name="Key"/> (<paramref name="For"/>) and that leave it off
/// (<paramref name="Against"/>); abstentions are neither. Elected only with more for than against.
/// </summary>
[method: JsonConstructor]
internal sealed record CandidateSupport(string Key, int For, int Against);

/// <summary>
/// A YesNo tally. Abstentions are counted and shown but are neither for nor against
/// (statutes Art. 10.2).
/// </summary>
[method: JsonConstructor]
internal sealed record YesNoTally(int Yes, int No, int Abstain);

/// <summary>
/// One instant-runoff round.
/// </summary>
/// <param name="Number">1-based round number.</param>
/// <param name="Counts">First-preference count per still-continuing option.</param>
/// <param name="Exhausted">Ballots that no longer rank any continuing option, plus abstentions.</param>
/// <param name="EliminatedKey">The option eliminated at the end of this round; null in the deciding round.</param>
/// <param name="WinnerKey">The option that reached a majority in this round, if any.</param>
[method: JsonConstructor]
internal sealed record InstantRunoffRound(
    int Number,
    IReadOnlyDictionary<string, int> Counts,
    int Exhausted,
    string? EliminatedKey,
    string? WinnerKey);

/// <summary>
/// One counting note, stored structurally so the members' results page can render it in the
/// viewer's culture. Storing the English sentence instead would freeze it into
/// <c>ResultJson</c> for the life of the record and show English to every other culture.
/// </summary>
/// <param name="Kind">Which note this is; the rendered sentence comes from the resx.</param>
/// <param name="Round">The round it applies to; 0 when the note is not about one round.</param>
/// <param name="TiedCount">How many options were tied; 0 when the note is not about a tie.</param>
[method: JsonConstructor]
internal sealed record AssemblyVoteNote(AssemblyVoteNoteKind Kind, int Round, int TiedCount)
{
    /// <summary>
    /// The <c>GovernanceResource</c> key that renders this note. Every key is a literal here
    /// so a rename or a missing culture is caught by the resx parity tests rather than
    /// surfacing as a raw key on a results page.
    /// </summary>
    public string ResourceKey =>
        Kind switch
        {
            AssemblyVoteNoteKind.NoMajority => "Governance_Votes_Note_NoMajority",
            AssemblyVoteNoteKind.DecidingRoundLevel => "Governance_Votes_Note_DecidingRoundLevel",
            AssemblyVoteNoteKind.TieBrokenByPreviousRound => "Governance_Votes_Note_TieBrokenByPreviousRound",
            _ => "Governance_Votes_Note_TieBrokenByAuthoredOrder"
        };
}

/// <summary>The counting notes an instant-runoff result (stored before ranked pairs) can carry.</summary>
internal enum AssemblyVoteNoteKind
{
    /// <summary>One option was left and it still held no majority: nothing to declare.</summary>
    NoMajority = 0,

    /// <summary>Two options, equal counts: a tie, not an elimination (statutes Art. 10.2).</summary>
    DecidingRoundLevel = 1,

    /// <summary>An elimination tie broken by fewest votes in the previous round.</summary>
    TieBrokenByPreviousRound = 2,

    /// <summary>An elimination tie broken by authored option order.</summary>
    TieBrokenByAuthoredOrder = 3
}

/// <summary>How the ballots were counted.</summary>
internal enum AssemblyVoteMethod
{
    /// <summary>For / against / abstain against a simple or two-thirds majority.</summary>
    YesNo = 0,

    /// <summary>Instant-runoff; only results stored before ranked pairs carry it.</summary>
    InstantRunoff = 1,

    /// <summary>Ranked pairs, one seat at a time; the result stores the pair counts.</summary>
    RankedPairs = 2
}

/// <summary>
/// The outcome of a vote. <see cref="Tie"/> is terminal for the system: statutes Art. 10.2
/// gives the President the casting vote, and the Secretary records it in the acta.
/// </summary>
internal enum AssemblyVoteVerdict
{
    /// <summary>The motion carried, or an option reached a majority.</summary>
    Passed = 0,

    /// <summary>The motion did not carry.</summary>
    Failed = 1,

    /// <summary>Tied. Never resolved in-system.</summary>
    Tie = 2
}

// Worked out from the stored pair counts on every read, never stored.

/// <summary>
/// Who one ranked count elects, and every step, so a member can check it by hand.
/// </summary>
/// <param name="Candidates">
/// Who was in the pairs count once earlier winners and anyone without a majority were left out,
/// in authored order.
/// </param>
/// <param name="Seats">How many people the vote elects.</param>
/// <param name="Elected">Elected under every tie-break order; in seat order where the steps show it.</param>
/// <param name="Tied">Who could take the <paramref name="TiedSeats"/> left over; the count does not pick.</param>
/// <param name="TiedSeats">Seats the count leaves undecided.</param>
/// <param name="Steps">Each seat's count, up to and including the first seat that needed a tie-break.</param>
/// <param name="EveryOrderRuns">How many tie-break orders were counted; 0 when none was needed or checked.</param>
/// <param name="NoMajority">Left out for not having more for than against, in authored order.</param>
/// <param name="VacantSeats">Seats nobody with a majority was left to take. Not a tie.</param>
/// <param name="TieOutcomes">
/// Each distinct way the tie-break orders fill the tied seats: who takes them, in authored order.
/// Null when the orders were not counted.
/// </param>
internal sealed record ElectionCount(
    IReadOnlyList<string> Candidates,
    int Seats,
    IReadOnlyList<string> Elected,
    IReadOnlyList<string> Tied,
    int TiedSeats,
    IReadOnlyList<SeatStep> Steps,
    int EveryOrderRuns,
    IReadOnlyList<string> NoMajority,
    int VacantSeats,
    IReadOnlyList<IReadOnlyList<string>>? TieOutcomes = null);

/// <summary>One seat's count: the pair wins in the order taken, and who nobody beats.</summary>
internal sealed record SeatStep(int Seat, IReadOnlyList<LockStep> Locks, IReadOnlyList<string> Unbeaten)
{
    /// <summary>Equal wins where one was skipped, or several unbeaten: another order could differ.</summary>
    public bool NeedsTieBreak => Unbeaten.Count != 1 || Locks.Any(l => l.LevelStrength);
}

/// <summary>
/// One pair win: kept, or skipped because it would contradict the wins kept before it.
/// <paramref name="LevelStrength"/> marks a win with the same margin and votes as another, in a
/// group of such equals where one was skipped: the order among them could change what is kept.
/// </summary>
internal sealed record LockStep(string Winner, string Loser, int For, int Against, bool Kept, bool LevelStrength)
{
    public int Margin => For - Against;
}

/// <summary>
/// One audience's outcome after the earlier ranked items of the same assembly. While an earlier
/// item is undecided, <paramref name="WaitingFor"/> names it and there are no branches; when an
/// earlier item left a seat tied, there is one branch per way that tie could fall.
/// </summary>
internal sealed record AssemblyElection(ChainTitle? WaitingFor, IReadOnlyList<ElectionBranch> Branches);

/// <summary>
/// One way the chain could stand: what is assumed about earlier ties, who is left out because an
/// earlier item elected them (only people standing here), and the count.
/// </summary>
internal sealed record ElectionBranch(
    IReadOnlyList<ChainExclusion> Assumed,
    IReadOnlyList<ChainExclusion> Excluded,
    ElectionCount Count);

/// <summary>People elected, or assumed elected, in the earlier agenda item <paramref name="Item"/>.</summary>
internal sealed record ChainExclusion(ChainTitle Item, IReadOnlyList<string> Keys);

/// <summary>
/// An earlier agenda item's title: <paramref name="Shown"/> in the viewer's culture for the page and
/// CSV, <paramref name="Acta"/> in the item's official culture for the acta.
/// </summary>
internal sealed record ChainTitle(string Shown, string Acta);

/// <summary>Both audiences' outcomes; null on a vote that is not counted by ranked pairs.</summary>
internal sealed record AssemblyElections(AssemblyElection Official, AssemblyElection? Indicative);
