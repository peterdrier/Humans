using NodaTime;

namespace Humans.Governance.Domain;

/// <summary>
/// A roster member's current standing ballot — one per roster row, changeable until the
/// vote closes.
/// </summary>
/// <remarks>
/// The ballot content lives here and in <see cref="AssemblyBallotHistory"/> and nowhere
/// else: the audit entry for a cast or a change names the voter and the vote but never the
/// choice, so the audit log can be read freely without breaking the embargo. The history goes
/// at close and the choice when the Board shreds the assembly's ballots, so neither outlives
/// the challenge window.
/// </remarks>
internal sealed class AssemblyBallot
{
    public Guid Id { get; init; }

    public Guid VoteId { get; init; }

    public AssemblyVote Vote { get; set; } = null!;

    /// <summary>
    /// The roster row this ballot belongs to. Intra-section FK: the ballot is tied to the
    /// entitlement, not to the user directly, so erasure can anonymize the roster row and
    /// leave the ballot standing as part of the association's record.
    /// </summary>
    public Guid RosterId { get; init; }

    public AssemblyVoteRoster Roster { get; set; } = null!;

    /// <summary>
    /// The recorded answer. <see cref="AssemblyBallotChoice.Ranked"/> on a RankedChoice
    /// vote, where the preference order is in <see cref="Ranking"/>. Null once shredded: the row
    /// then only records that this roster member voted.
    /// </summary>
    public AssemblyBallotChoice? Choice { get; set; }

    /// <summary>
    /// Ordered option keys, best first; RankedChoice only. A partial ranking is valid —
    /// unranked options are simply never preferred.
    /// </summary>
    public IReadOnlyList<string>? Ranking { get; set; }

    /// <summary>1 on the first cast, incremented on every change.</summary>
    public int Revision { get; set; }

    public Instant CastAt { get; init; }

    /// <summary>When the member last changed it; equals <see cref="CastAt"/> at revision 1.</summary>
    public Instant UpdatedAt { get; set; }

    /// <summary>Earlier revisions, deleted when the vote closes. Aggregate-local navigation.</summary>
    public ICollection<AssemblyBallotHistory> History { get; } = [];
}
