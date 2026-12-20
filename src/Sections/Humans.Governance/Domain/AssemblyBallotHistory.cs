using NodaTime;

namespace Humans.Governance.Domain;

/// <summary>
/// One recorded revision of a ballot. Never updated; deleted when the vote closes, since only the
/// standing ballot is counted and members asked that their votes not be kept (Peter, 2026-12-20).
/// </summary>
internal sealed class AssemblyBallotHistory
{
    public Guid Id { get; init; }

    public Guid BallotId { get; init; }

    public AssemblyBallot Ballot { get; set; } = null!;

    public int Revision { get; init; }

    public AssemblyBallotChoice Choice { get; init; }

    public IReadOnlyList<string>? Ranking { get; init; }

    public Instant RecordedAt { get; init; }
}
