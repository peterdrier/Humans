using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;

namespace Humans.Governance.Services;

/// <summary>An open agenda item the viewer may vote on; <paramref name="Number"/> is its place on the agenda.</summary>
internal sealed record AssemblyVoteStep(Guid VoteId, int Number, string Title, bool HasBallot);

/// <summary>
/// One member's way through an assembly's voting: the open items whose voter list they are on, in agenda order.
/// Built from their own vote list, so it knows whether they voted, never how anyone voted.
/// </summary>
internal sealed class AssemblyVoteSteps
{
    private AssemblyVoteSteps(IReadOnlyList<AssemblyVoteStep> all) => All = all;

    public IReadOnlyList<AssemblyVoteStep> All { get; }

    public int Voted => All.Count(s => s.HasBallot);

    public static AssemblyVoteSteps For(GeneralAssemblyAgenda agenda, IEnumerable<AssemblyVoteListItem> mine)
    {
        var onRoster = mine.Where(v => v.IsOnRoster).ToDictionary(v => v.Id);
        return new([
            .. agenda.Items
                .Select((item, i) => (Item: item, Number: i + 1))
                .Where(x => x.Item.Status == AssemblyVoteStatus.Open && onRoster.ContainsKey(x.Item.VoteId))
                .Select(x => new AssemblyVoteStep(x.Item.VoteId, x.Number, x.Item.Title, onRoster[x.Item.VoteId].HasBallot))
        ]);
    }

    public AssemblyVoteStep? Find(Guid voteId) => All.FirstOrDefault(s => s.VoteId == voteId);

    /// <summary>The first step without the viewer's ballot; null once every step has one.</summary>
    public AssemblyVoteStep? First() => All.FirstOrDefault(s => !s.HasBallot);

    /// <summary>
    /// Where to go after <paramref name="voteId"/>: the next step without a ballot, else the first earlier one
    /// (a skipped item). Null means the summary. One rule for the first pass, skipping and changing a vote.
    /// </summary>
    public AssemblyVoteStep? Next(Guid voteId)
    {
        var at = IndexOf(voteId);
        return All.Skip(at + 1).Concat(All.Take(Math.Max(at, 0))).FirstOrDefault(s => !s.HasBallot);
    }

    public AssemblyVoteStep? Previous(Guid voteId)
    {
        var at = IndexOf(voteId);
        return at > 0 ? All[at - 1] : null;
    }

    /// <summary>1-based place among the steps; 0 when it is not one.</summary>
    public int Position(Guid voteId) => IndexOf(voteId) + 1;

    private int IndexOf(Guid voteId)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (All[i].VoteId == voteId) return i;
        }
        return -1;
    }
}
