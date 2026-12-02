using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;

namespace Humans.Governance.Services;

/// <summary>
/// Pure — no repository, clock or I/O — so the counting rules can be tested directly and checked
/// by hand. Never resolves a tie: on a YesNo vote statutes Art. 10.2 gives the President the
/// casting vote; a ranked count reports a tied seat and leaves it to the assembly, and a seat no
/// candidate with a majority (Art. 11.2) can take stays vacant.
/// </summary>
internal static class AssemblyVoteCounting
{
    /// <summary>
    /// One ballot reduced to what counting needs. Keeps the counting rules independent of
    /// the EF entity, which never leaves the section.
    /// </summary>
    internal sealed record CountableBallot(AssemblyBallotChoice Choice, IReadOnlyList<string>? Ranking);

    /// <summary>
    /// Counts a YesNo vote. Abstentions are tallied and shown but excluded from the
    /// majority on both sides (statutes Art. 10.2).
    /// </summary>
    public static (YesNoTally Tally, AssemblyVoteVerdict Verdict) CountYesNo(
        IReadOnlyCollection<CountableBallot> ballots,
        RequiredMajority requiredMajority)
    {
        var yes = ballots.Count(b => b.Choice == AssemblyBallotChoice.Yes);
        var no = ballots.Count(b => b.Choice == AssemblyBallotChoice.No);
        var abstain = ballots.Count(b => b.Choice == AssemblyBallotChoice.Abstain);

        return (new YesNoTally(yes, no, abstain), Verdict(yes, no, requiredMajority));
    }

    private static AssemblyVoteVerdict Verdict(int yes, int no, RequiredMajority requiredMajority)
    {
        // Nobody voted for or against: there is no majority to have reached, whatever the
        // threshold arithmetic would say about zero.
        if (yes + no == 0)
        {
            return requiredMajority == RequiredMajority.Simple
                ? AssemblyVoteVerdict.Tie
                : AssemblyVoteVerdict.Failed;
        }

        if (requiredMajority == RequiredMajority.TwoThirds)
        {
            // ceil(2/3 × cast) without floating point, so the boundary case is exact.
            var threshold = (2 * (yes + no) + 2) / 3;
            return yes >= threshold ? AssemblyVoteVerdict.Passed : AssemblyVoteVerdict.Failed;
        }

        if (yes > no) return AssemblyVoteVerdict.Passed;
        return yes < no ? AssemblyVoteVerdict.Failed : AssemblyVoteVerdict.Tie;
    }

    /// <summary>
    /// Step 1 of a ranked count: for every pair of options, in authored order, how many ballots put
    /// each above the other. A ranked option is above every unranked one; two unranked options are
    /// level on that ballot; an abstention ranks nobody. These counts are what a closed vote stores.
    /// </summary>
    public static IReadOnlyList<PairCount> CountPairs(
        IReadOnlyCollection<CountableBallot> ballots, IReadOnlyList<string> options)
    {
        var rankings = ballots
            .Where(b => b.Choice == AssemblyBallotChoice.Ranked && b.Ranking is { Count: > 0 })
            .Select(b => b.Ranking!)
            .ToList();

        var pairs = new List<PairCount>();
        for (var i = 0; i < options.Count; i++)
        {
            for (var j = i + 1; j < options.Count; j++)
            {
                var first = rankings.Count(r => Place(r, options[i]) < Place(r, options[j]));
                var second = rankings.Count(r => Place(r, options[j]) < Place(r, options[i]));
                pairs.Add(new PairCount(options[i], options[j], first, second));
            }
        }

        return pairs;
    }

    /// <summary>
    /// Step 1 too: per option, the ballots that rank it (for) and the ranked ballots that leave it
    /// off (against). An abstention is neither (statutes Art. 11.2 asks for more for than against).
    /// </summary>
    public static IReadOnlyList<CandidateSupport> CountSupport(
        IReadOnlyCollection<CountableBallot> ballots, IReadOnlyList<string> options)
    {
        var rankings = ballots
            .Where(b => b.Choice == AssemblyBallotChoice.Ranked)
            .Select(b => b.Ranking ?? [])
            .ToList();

        return options
            .Select(key =>
            {
                var votesFor = rankings.Count(r => r.Contains(key, StringComparer.Ordinal));
                return new CandidateSupport(key, votesFor, rankings.Count - votesFor);
            })
            .ToList();
    }

    private static int Place(IReadOnlyList<string> ranking, string key)
    {
        for (var i = 0; i < ranking.Count; i++)
        {
            if (string.Equals(ranking[i], key, StringComparison.Ordinal)) return i;
        }

        return int.MaxValue;
    }

    /// <summary>Above this many candidates a needed tie-break is not run under every order.</summary>
    internal const int MaxEveryOrderCandidates = 8;

    /// <summary>
    /// Works out who is elected from stored counts: the one function every surface calls. Leaves out
    /// earlier winners, then anyone without more for than against; the pairs count fills the seats
    /// from who is left. Never picks: a seat only some tie-break orders would fill is reported tied,
    /// and a seat nobody left can take is vacant.
    /// </summary>
    /// <param name="pairs">The stored pair counts.</param>
    /// <param name="support">The stored for and against counts per option.</param>
    /// <param name="options">Option keys in authored order.</param>
    /// <param name="seats">How many people the vote elects.</param>
    /// <param name="excluded">People elected in an earlier item of the same assembly.</param>
    public static ElectionCount Elect(
        IReadOnlyList<PairCount> pairs, IReadOnlyList<CandidateSupport> support,
        IReadOnlyList<string> options, int seats, IReadOnlySet<string> excluded)
    {
        var majority = support.Where(s => s.For > s.Against).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var standing = options.Where(k => !excluded.Contains(k)).ToList();
        var noMajority = standing.Where(k => !majority.Contains(k)).ToList();
        var candidates = standing.Where(majority.Contains).ToList();
        if (candidates.Count <= seats)
        {
            return new ElectionCount(candidates, seats, candidates, [], 0, [], EveryOrderRuns: 0,
                noMajority, VacantSeats: seats - candidates.Count);
        }

        var wins = Wins(pairs, candidates);

        // Authored order stands in as the tie-break only to detect that one is needed: the count
        // stops at that seat, so nothing shown or elected depends on it.
        var elected = new List<string>();
        var steps = new List<SeatStep>();
        while (elected.Count < seats)
        {
            var step = Seat(wins, [.. candidates.Except(elected, StringComparer.Ordinal)], elected.Count + 1, candidates);
            steps.Add(step);
            if (step.NeedsTieBreak) break;
            elected.Add(step.Unbeaten[0]);
        }

        if (elected.Count == seats)
        {
            return new ElectionCount(candidates, seats, elected, [], 0, steps, EveryOrderRuns: 0, noMajority, 0);
        }

        if (candidates.Count > MaxEveryOrderCandidates)
        {
            var open = candidates.Except(elected, StringComparer.Ordinal).ToList();
            return new ElectionCount(candidates, seats, elected, open, seats - elected.Count, steps, EveryOrderRuns: 0, noMajority, 0);
        }

        // The whole count again under every order of the candidates as the tie-break.
        var outcomes = Orders(candidates).Select(order => ElectUnder(wins, candidates, seats, order)).ToList();
        var sure = elected
            .Concat(candidates.Where(c => !elected.Contains(c) && outcomes.All(o => o.Contains(c))))
            .ToList();
        var tied = candidates.Where(c => !sure.Contains(c) && outcomes.Any(o => o.Contains(c))).ToList();
        var tieOutcomes = outcomes
            .Select(o => (IReadOnlyList<string>)[.. tied.Where(o.Contains)])
            .DistinctBy(pick => string.Join('\n', pick), StringComparer.Ordinal)
            .ToList();

        return new ElectionCount(candidates, seats, sure, tied, seats - sure.Count, steps, outcomes.Count, noMajority, 0, tieOutcomes);
    }

    /// <summary>Every pair one candidate wins outright; a level pair is nobody's win.</summary>
    private static List<PairWin> Wins(IReadOnlyList<PairCount> pairs, List<string> candidates) =>
        pairs
            .Where(p => candidates.Contains(p.First) && candidates.Contains(p.Second))
            .Where(p => p.PreferFirst != p.PreferSecond)
            .Select(p => p.PreferFirst > p.PreferSecond
                ? new PairWin(p.First, p.Second, p.PreferFirst, p.PreferSecond)
                : new PairWin(p.Second, p.First, p.PreferSecond, p.PreferFirst))
            .ToList();

    /// <summary>
    /// One seat: sort the wins by margin then winning votes (<paramref name="tieBreak"/> orders
    /// equals), keep each unless it would contradict those kept, and list who nobody beats.
    /// </summary>
    private static SeatStep Seat(List<PairWin> wins, List<string> remaining, int seat, List<string> tieBreak)
    {
        int Rank(string key) => tieBreak.IndexOf(key);

        var sorted = wins
            .Where(w => remaining.Contains(w.Winner) && remaining.Contains(w.Loser))
            .OrderByDescending(w => w.Margin)
            .ThenByDescending(w => w.For)
            .ThenBy(w => Rank(w.Winner))
            .ThenBy(w => Rank(w.Loser))
            .ToList();

        var beats = remaining.ToDictionary(c => c, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var kept = new List<bool>();
        foreach (var win in sorted)
        {
            kept.Add(!Reaches(beats, win.Loser, win.Winner));
            if (kept[^1]) beats[win.Winner].Add(win.Loser);
        }

        // Equal wins all kept are kept in any order. Only a group of equals with one skipped
        // could come out differently in another order, so only that group is a tie.
        bool Equal(int i, int j) => sorted[i].Margin == sorted[j].Margin && sorted[i].For == sorted[j].For;
        var all = Enumerable.Range(0, sorted.Count).ToList();
        var locks = all
            .Select(i => new LockStep(sorted[i].Winner, sorted[i].Loser, sorted[i].For, sorted[i].Against, kept[i],
                LevelStrength: all.Any(j => j != i && Equal(i, j)) && all.Any(j => Equal(i, j) && !kept[j])))
            .ToList();

        var beaten = locks.Where(l => l.Kept).Select(l => l.Loser).ToHashSet(StringComparer.Ordinal);
        var unbeaten = remaining.Where(c => !beaten.Contains(c)).OrderBy(Rank).ToList();
        return new SeatStep(seat, locks, unbeaten);
    }

    private static bool Reaches(Dictionary<string, HashSet<string>> beats, string from, string to)
    {
        var pending = new Stack<string>([from]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var current))
        {
            if (string.Equals(current, to, StringComparison.Ordinal)) return true;
            if (!seen.Add(current)) continue;
            foreach (var next in beats[current]) pending.Push(next);
        }

        return false;
    }

    /// <summary>The whole seat loop with <paramref name="tieBreak"/> settling every tie.</summary>
    private static HashSet<string> ElectUnder(
        List<PairWin> wins, List<string> candidates, int seats, List<string> tieBreak)
    {
        var elected = new HashSet<string>(StringComparer.Ordinal);
        for (var seat = 1; seat <= seats; seat++)
        {
            elected.Add(Seat(wins, [.. candidates.Where(c => !elected.Contains(c))], seat, tieBreak).Unbeaten[0]);
        }

        return elected;
    }

    private static IEnumerable<List<string>> Orders(List<string> items)
    {
        if (items.Count <= 1)
        {
            yield return [.. items];
            yield break;
        }

        foreach (var first in items)
        {
            foreach (var rest in Orders([.. items.Where(i => !string.Equals(i, first, StringComparison.Ordinal))]))
            {
                yield return [first, .. rest];
            }
        }
    }

    private sealed record PairWin(string Winner, string Loser, int For, int Against)
    {
        public int Margin => For - Against;
    }

    /// <summary>
    /// One ranked agenda item as an earlier link in the chain. <paramref name="Result"/> is null
    /// while the item is still Draft or Open.
    /// </summary>
    internal sealed record ChainItem(
        ChainTitle Title, AssemblyVoteAudienceResult? Result, IReadOnlyList<string> Options, int Seats);

    /// <summary>
    /// Elects <paramref name="item"/> after the earlier ranked items of its assembly, in agenda
    /// order: anyone elected earlier cannot take a seat here. An earlier tied seat splits the
    /// outcome into one branch per joint outcome its tie-break orders produce (any choice among
    /// the tied when the orders were not counted); an undecided earlier item names nobody.
    /// </summary>
    public static AssemblyElection ElectInChain(IReadOnlyList<ChainItem> earlier, ChainItem item)
    {
        List<(List<ChainExclusion> Assumed, List<ChainExclusion> Excluded)> branches = [([], [])];

        foreach (var link in earlier)
        {
            if (link.Result is null) return new AssemblyElection(link.Title, []);

            var next = new List<(List<ChainExclusion>, List<ChainExclusion>)>();
            foreach (var (assumed, excluded) in branches)
            {
                var count = Outcome(link, Keys(excluded));
                if (count.TiedSeats == 0)
                {
                    next.Add((assumed, [.. excluded, new ChainExclusion(link.Title, count.Elected)]));
                    continue;
                }

                foreach (var pick in count.TieOutcomes ?? Subsets(count.Tied, count.TiedSeats, 0))
                {
                    next.Add((
                        [.. assumed, new ChainExclusion(link.Title, pick)],
                        [.. excluded, new ChainExclusion(link.Title, [.. count.Elected, .. pick])]));
                }
            }

            branches = next;
        }

        return new AssemblyElection(null, branches
            .Select(b => new ElectionBranch(
                b.Assumed,
                b.Excluded
                    .Select(e => e with { Keys = [.. e.Keys.Where(k => item.Options.Contains(k, StringComparer.Ordinal))] })
                    .Where(e => e.Keys.Count > 0)
                    .ToList(),
                Outcome(item, Keys(b.Excluded))))
            .ToList());
    }

    private static HashSet<string> Keys(IEnumerable<ChainExclusion> exclusions) =>
        exclusions.SelectMany(e => e.Keys).ToHashSet(StringComparer.Ordinal);

    /// <summary>A stored instant-runoff result (counted before ranked pairs) elects its winner only.</summary>
    private static ElectionCount Outcome(ChainItem item, IReadOnlySet<string> excluded)
    {
        if (item.Result!.Pairs is { } pairs) return Elect(pairs, item.Result.Support ?? [], item.Options, item.Seats, excluded);

        IReadOnlyList<string> winner = item.Result.WinnerKey is { } key && !excluded.Contains(key) ? [key] : [];
        return new ElectionCount(item.Options, 1, winner, [], 0, [], EveryOrderRuns: 0, [], 0);
    }

    private static IEnumerable<IReadOnlyList<string>> Subsets(IReadOnlyList<string> items, int size, int from)
    {
        if (size == 0)
        {
            yield return [];
            yield break;
        }

        for (var i = from; i <= items.Count - size; i++)
        {
            foreach (var rest in Subsets(items, size - 1, i + 1))
            {
                yield return [items[i], .. rest];
            }
        }
    }
}
