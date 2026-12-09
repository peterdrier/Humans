using AwesomeAssertions;
using Humans.Governance.Domain;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;

using Xunit;

namespace Humans.Governance.Tests.Services;

using CountableBallot = AssemblyVoteCounting.CountableBallot;

/// <summary>
/// The pure counting rules: YesNo majorities and ranked pairs, with no clock and no
/// repository — see <c>Docs/features/assembly-votes.md</c>'s Implementation checklist.
/// </summary>
public sealed class AssemblyVoteCountingTests
{
    [HumansFact]
    public void CountYesNo_Simple_MoreYesThanNo_Passes()
    {
        var ballots = Ballots(Yes, Yes, Yes, No);

        var (tally, verdict) = AssemblyVoteCounting.CountYesNo(ballots, RequiredMajority.Simple);

        tally.Should().Be(new YesNoTally(3, 1, 0));
        verdict.Should().Be(AssemblyVoteVerdict.Passed);
    }

    [HumansFact]
    public void CountYesNo_Simple_MoreNoThanYes_Fails()
    {
        var ballots = Ballots(Yes, No, No, No);

        var (_, verdict) = AssemblyVoteCounting.CountYesNo(ballots, RequiredMajority.Simple);

        verdict.Should().Be(AssemblyVoteVerdict.Failed);
    }

    [HumansFact]
    public void CountYesNo_Simple_ExactTie_IsReportedAsTie()
    {
        var ballots = Ballots(Yes, Yes, No, No, Abstain);

        var (tally, verdict) = AssemblyVoteCounting.CountYesNo(ballots, RequiredMajority.Simple);

        tally.Should().Be(new YesNoTally(2, 2, 1));
        verdict.Should().Be(AssemblyVoteVerdict.Tie);
    }

    // xUnit needs the test class and its signatures public, and AssemblyVoteVerdict is
    // internal to the section, so the expectation travels as a bool rather than the enum.
    [HumansTheory]
    // ceil(2/3 * 3) = 2
    [InlineData(2, 1, true)]
    [InlineData(1, 2, false)]
    // ceil(2/3 * 6) = 4
    [InlineData(4, 2, true)]
    [InlineData(3, 3, false)] // just below the 4/6 threshold
    // ceil(2/3 * 7) = 5
    [InlineData(5, 2, true)]
    [InlineData(4, 3, false)] // just below the 5/7 threshold
    public void CountYesNo_TwoThirds_BoundaryCases(int yes, int no, bool expectedToPass)
    {
        var ballots = Ballots([.. Enumerable.Repeat(Yes, yes), .. Enumerable.Repeat(No, no)]);

        var (_, verdict) = AssemblyVoteCounting.CountYesNo(ballots, RequiredMajority.TwoThirds);

        verdict.Should().Be(expectedToPass ? AssemblyVoteVerdict.Passed : AssemblyVoteVerdict.Failed);
    }

    [HumansFact]
    public void CountYesNo_TwoThirds_AbstainsExcludedFromBase()
    {
        // 2 of 3 cast (excluding two abstentions) reaches ceil(2/3*3) = 2.
        var ballots = Ballots(Yes, Yes, No, Abstain, Abstain);

        var (tally, verdict) = AssemblyVoteCounting.CountYesNo(ballots, RequiredMajority.TwoThirds);

        tally.Abstain.Should().Be(2);
        verdict.Should().Be(AssemblyVoteVerdict.Passed);
    }

    [HumansFact]
    public void CountYesNo_ZeroBallots_Simple_IsTie()
    {
        var (_, verdict) = AssemblyVoteCounting.CountYesNo([], RequiredMajority.Simple);

        verdict.Should().Be(AssemblyVoteVerdict.Tie);
    }

    [HumansFact]
    public void CountYesNo_ZeroBallots_TwoThirds_Fails()
    {
        var (_, verdict) = AssemblyVoteCounting.CountYesNo([], RequiredMajority.TwoThirds);

        verdict.Should().Be(AssemblyVoteVerdict.Failed);
    }

    [HumansFact]
    public void CountPairs_UnrankedOrAbstain_FollowsTheBallotRules()
    {
        // A ranked option is above every unranked one; unranked ones are level; Abstain ranks nobody.
        var pairs = AssemblyVoteCounting.CountPairs(
            Ballots(Ranked("a"), Ranked("b", "c"), new CountableBallot(Abstain, null)), ["a", "b", "c"]);

        pairs.Should().Equal(
            new PairCount("a", "b", 1, 1),
            new PairCount("a", "c", 1, 1),
            new PairCount("b", "c", 1, 0));
    }

    [HumansFact]
    public void CountSupport_Abstain_IsNeitherForNorAgainst()
    {
        var support = AssemblyVoteCounting.CountSupport(
            Ballots(Ranked("a"), Ranked("a", "b"), new CountableBallot(Abstain, null)), ["a", "b"]);

        support.Should().Equal(new CandidateSupport("a", 2, 0), new CandidateSupport("b", 1, 1));
    }

    [HumansFact]
    public void Elect_ForEqualToAgainst_IsNotElected()
    {
        // a is ranked once and left off once: level is not a majority, so the second seat is vacant.
        var count = Elect(Ballots(Ranked("a", "b"), Ranked("b")), ["a", "b"], 2);

        count.Elected.Should().Equal("b");
        count.NoMajority.Should().Equal("a");
        count.VacantSeats.Should().Be(1);
        count.TiedSeats.Should().Be(0);
    }

    [HumansFact]
    public void Elect_BestPairRecordWithoutMajority_IsNotElected()
    {
        // a beats b 2 to 1 and nobody beats a, so the pairs alone would elect a; but only 2 of 5
        // ballots rank a. b is ranked on 3 of 5 and takes the seat.
        string[] options = ["a", "b", "c"];
        var ballots = Ballots(Ranked("a", "b"), Ranked("a", "b"), Ranked("b"), Ranked("c"), Ranked("c"));

        var count = Elect(ballots, options, 1);

        AssemblyVoteCounting.CountPairs(ballots, options).Should().Contain(new PairCount("a", "b", 2, 1));
        count.NoMajority.Should().Equal("a", "c");
        count.Elected.Should().Equal("b");
    }

    [HumansFact]
    public void Elect_NobodyWithMajority_LeavesTheSeatVacant()
    {
        var count = Elect(Ballots(Ranked("a"), Ranked("b"), new CountableBallot(Abstain, null)), ["a", "b"], 1);

        count.Elected.Should().BeEmpty();
        count.Tied.Should().BeEmpty();
        count.VacantSeats.Should().Be(1);
    }

    [HumansTheory]
    [InlineData(2, 1, true)]
    [InlineData(1, 1, false)]
    public void Elect_OneCandidate_NeedsMoreForThanAgainst(int votesFor, int against, bool elected)
    {
        // A lone candidate's No ballot is a ranked ballot that leaves them off.
        var ballots = Ballots([.. Enumerable.Repeat(Ranked("a"), votesFor), .. Enumerable.Repeat(Ranked(), against)]);

        var count = Elect(ballots, ["a"], 1);

        count.Elected.Should().HaveCount(elected ? 1 : 0);
        count.VacantSeats.Should().Be(elected ? 0 : 1);
    }

    [HumansFact]
    public void Elect_CondorcetWinner_TakesTheSeat()
    {
        var count = Elect(Ballots(Ranked("b", "a"), Ranked("b", "a"), Ranked("a", "b")), ["a", "b"], 1);

        count.Elected.Should().Equal("b");
        count.TiedSeats.Should().Be(0);
    }

    [HumansFact]
    public void Elect_Cycle_StepsMatchTheHandCount()
    {
        // Worked by hand: a over b 6 to 3, c over a 5 to 4, b over c 7 to 2 — a cycle.
        // Strongest first: b>c (margin 5) kept, a>b (3) kept, c>a (1) skipped because a>b>c
        // already puts a above c. Nobody beats a in the kept list, so a takes seat 1.
        var count = Elect(CycleBallots(), ["a", "b", "c"], 1);

        count.Elected.Should().Equal("a");
        count.Steps.Should().ContainSingle();
        count.Steps[0].Locks.Should().Equal(
            new LockStep("b", "c", 7, 2, Kept: true, LevelStrength: false),
            new LockStep("a", "b", 6, 3, Kept: true, LevelStrength: false),
            new LockStep("c", "a", 5, 4, Kept: false, LevelStrength: false));
        count.Steps[0].Unbeaten.Should().Equal("a");
        count.EveryOrderRuns.Should().Be(0);
    }

    [HumansFact]
    public void Elect_TwoSeats_RecountsWithoutTheFirstWinner()
    {
        var count = Elect(CycleBallots(), ["a", "b", "c"], 2);

        count.Elected.Should().Equal("a", "b");
        count.Steps.Select(s => s.Unbeaten[0]).Should().Equal("a", "b");
        count.Steps[1].Locks.Should().Equal(new LockStep("b", "c", 7, 2, Kept: true, LevelStrength: false));
    }

    [HumansFact]
    public void Elect_ExcludedCandidate_IsLeftOutOfTheCount()
    {
        var count = Elect(CycleBallots(), ["a", "b", "c"], 1, Set("a"));

        count.Candidates.Should().Equal("b", "c");
        count.Elected.Should().Equal("b");
    }

    [HumansFact]
    public void Elect_CandidatesNoMoreThanSeats_ElectsEveryone()
    {
        var count = Elect(CycleBallots(), ["a", "b", "c"], 2, Set("a"));

        count.Elected.Should().Equal("b", "c");
        count.Steps.Should().BeEmpty();
    }

    [HumansFact]
    public void Elect_ExactTieForLastSeat_IsReportedTied()
    {
        // c beats both; a and b are level 2 to 2, so the second seat could go either way.
        var count = Elect(
            Ballots(Ranked("c", "a", "b"), Ranked("c", "a", "b"), Ranked("c", "b", "a"), Ranked("c", "b", "a")),
            ["a", "b", "c"], 2);

        count.Elected.Should().Equal("c");
        count.Tied.Should().Equal("a", "b");
        count.TiedSeats.Should().Be(1);
        count.EveryOrderRuns.Should().Be(6);
    }

    [HumansFact]
    public void Elect_LevelPairBothElected_IsNoTie()
    {
        // x and y are level, both beat z: which takes seat 1 depends on a tie-break, but with two
        // seats both are elected under every order, so nothing is tied.
        var count = Elect(Ballots(Ranked("x", "y", "z"), Ranked("y", "x", "z")), ["x", "y", "z"], 2);

        count.Elected.Should().Equal("x", "y");
        count.TiedSeats.Should().Be(0);
        count.Steps.Should().ContainSingle().Which.Unbeaten.Should().Equal("x", "y");
        count.EveryOrderRuns.Should().Be(6);
    }

    [HumansFact]
    public void Elect_PerfectCycle_TiesTheSeat()
    {
        // a over b, b over c, c over a, each 2 to 1: equally strong, so every order decides differently.
        var count = Elect(Ballots(Ranked("a", "b", "c"), Ranked("b", "c", "a"), Ranked("c", "a", "b")), ["a", "b", "c"], 1);

        count.Elected.Should().BeEmpty();
        count.Tied.Should().Equal("a", "b", "c");
    }

    [HumansFact]
    public void Elect_TieAboveEightCandidates_ReportsTheSeatsLeftTied()
    {
        string[] nine = ["a", "b", "c", "d", "e", "f", "g", "h", "i"];

        var count = Elect(Ballots(Ranked(nine), Ranked([.. Enumerable.Reverse(nine)])), nine, 2);

        count.Elected.Should().BeEmpty();
        count.Tied.Should().Equal(nine);
        count.TiedSeats.Should().Be(2);
        count.EveryOrderRuns.Should().Be(0);
    }

    [HumansFact]
    public void ElectInChain_ChainOfThree_LeavesOutEarlierWinners()
    {
        // The same five people stand three times; each item elects the best not yet elected.
        string[] five = ["a", "b", "c", "d", "e"];
        var ballots = Ballots(Ranked(five), Ranked(five), Ranked("e", "d", "c", "b", "a"));
        var president = Item("President", ballots, five, 1);
        var treasurer = Item("Treasurer", ballots, five, 1);
        var vocales = Item("Vocales", ballots, five, 2);

        var outcome = AssemblyVoteCounting.ElectInChain([president, treasurer], vocales);

        outcome.WaitingFor.Should().BeNull();
        var branch = outcome.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Should().BeEquivalentTo(
            [new ChainExclusion(Title("President"), ["a"]), new ChainExclusion(Title("Treasurer"), ["b"])],
            o => o.WithStrictOrdering());
        branch.Count.Elected.Should().Equal("c", "d");
    }

    [HumansFact]
    public void ElectInChain_EarlierItemOpen_NamesNoWinners()
    {
        var vocales = Item("Vocales", CycleBallots(), ["a", "b", "c"], 2);

        var outcome = AssemblyVoteCounting.ElectInChain(
            [new AssemblyVoteCounting.ChainItem(Title("Secretary"), null, ["a", "b"], 1)], vocales);

        outcome.WaitingFor.Should().Be(Title("Secretary"));
        outcome.Branches.Should().BeEmpty();
    }

    [HumansFact]
    public void ElectInChain_EarlierItemTied_BranchesPerTieOutcome()
    {
        var secretary = Item("Secretary", Ballots(Ranked("a", "b"), Ranked("b", "a")), ["a", "b"], 1);
        var vocal = Item("Vocal", CycleBallots(), ["a", "b", "c"], 1);

        var outcome = AssemblyVoteCounting.ElectInChain([secretary], vocal);

        outcome.Branches.Should().HaveCount(2);
        outcome.Branches[0].Assumed.Single().Keys.Should().Equal("a");
        outcome.Branches[0].Count.Elected.Should().Equal("b");
        outcome.Branches[1].Assumed.Single().Keys.Should().Equal("b");
        outcome.Branches[1].Count.Elected.Should().Equal("c");
    }

    [HumansFact]
    public void Elect_PairWins_SortByMarginBeforeWinningVotes()
    {
        // c over a 5 to 3 and b over c 4 to 2 (margin 2) are kept before a over b 5 to 4 (margin 1),
        // which is then skipped, so b takes the seat. Winning votes first would keep a over b and elect c.
        var count = Elect(
            Ballots(Ranked("b", "c"), Ranked("a"), Ranked("b"), Ranked("a"), Ranked("c", "a"), Ranked("c", "a", "b"),
                Ranked("b", "c", "a"), Ranked("a"), Ranked("b", "c", "a")),
            ["a", "b", "c"], 1);

        count.Elected.Should().Equal("b");
    }

    [HumansFact]
    public void Elect_TieAtEightCandidates_CountsEveryOrder()
    {
        string[] eight = ["a", "b", "c", "d", "e", "f", "g", "h"];

        var count = Elect(Ballots(Ranked(eight), Ranked([.. Enumerable.Reverse(eight)])), eight, 1);

        count.EveryOrderRuns.Should().Be(40320);
        count.Tied.Should().Equal(eight);
    }

    [HumansFact]
    public void ElectInChain_EarlierSeatsTied_BranchesPerOutcome()
    {
        // Every one of a, b, c, d wins a seat under some order, but no order elects a with d or b with d.
        string[] four = ["a", "b", "c", "d"];
        var board = Item("Board", Ballots(Ranked("a", "b", "c", "d"), Ranked("b", "c", "d", "a"), Ranked("c", "d", "a", "b")), four, 2);
        var later = Item("Later", Ballots(Ranked(four)), four, 1);

        var outcome = AssemblyVoteCounting.ElectInChain([board], later);

        outcome.Branches.Select(b => string.Join(',', b.Assumed.Single().Keys))
            .Should().BeEquivalentTo("a,b", "a,c", "b,c", "c,d");
    }

    /// <summary>
    /// The every-order rule against a direct enumeration of every way each tie could fall: every
    /// order of each group of equally strong wins, and every unbeaten candidate taking the seat,
    /// among the candidates with more for than against.
    /// </summary>
    [HumansFact]
    public void Elect_RandomSmallProfiles_MatchEveryTieResolution()
    {
        var random = new Random(20261201);
        for (var run = 0; run < 400; run++)
        {
            var options = new[] { "a", "b", "c", "d" }.Take(random.Next(2, 5)).ToList();
            var seats = random.Next(1, 4);
            var ballots = Enumerable.Range(0, random.Next(0, 9))
                .Select(_ => random.Next(6) == 0
                    ? new CountableBallot(Abstain, null)
                    : Ranked([.. options.OrderBy(_ => random.Next()).Take(random.Next(1, options.Count + 1))]))
                .ToList();
            var pairs = AssemblyVoteCounting.CountPairs(ballots, options);
            var majority = options
                .Where(o => ballots.Count(b => b.Ranking?.Contains(o, StringComparer.Ordinal) == true)
                            > ballots.Count(b => b.Choice == AssemblyBallotChoice.Ranked && b.Ranking?.Contains(o, StringComparer.Ordinal) != true))
                .ToList();

            var count = Elect(ballots, [.. options], seats);
            var outcomes = new List<HashSet<string>>();
            EveryResolution(pairs, majority, seats, [], outcomes);

            var sure = majority.Where(o => outcomes.All(s => s.Contains(o)));
            var possible = majority.Where(o => outcomes.Any(s => s.Contains(o)));
            count.NoMajority.Should().BeEquivalentTo(options.Except(majority, StringComparer.Ordinal), $"run {run}");
            count.Elected.Should().BeEquivalentTo(sure, $"run {run}");
            count.Elected.Concat(count.Tied).Should().BeEquivalentTo(possible, $"run {run}");
            count.VacantSeats.Should().Be(Math.Max(0, seats - majority.Count), $"run {run}");
        }
    }

    private static void EveryResolution(
        IReadOnlyList<PairCount> pairs, List<string> remaining, int seats, List<string> elected,
        List<HashSet<string>> outcomes)
    {
        if (seats == 0 || remaining.Count == 0)
        {
            outcomes.Add([.. elected]);
            return;
        }

        var groups = pairs
            .Where(p => remaining.Contains(p.First) && remaining.Contains(p.Second) && p.PreferFirst != p.PreferSecond)
            .Select(p => p.PreferFirst > p.PreferSecond
                ? (Winner: p.First, Loser: p.Second, For: p.PreferFirst, Against: p.PreferSecond)
                : (Winner: p.Second, Loser: p.First, For: p.PreferSecond, Against: p.PreferFirst))
            .GroupBy(w => (Margin: w.For - w.Against, w.For))
            .OrderByDescending(g => g.Key.Margin).ThenByDescending(g => g.Key.For)
            .Select(g => Permutations(g.ToList()).ToList())
            .ToList();

        var takers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sequence in Product(groups))
        {
            var beaten = new HashSet<(string, string)>();
            foreach (var (winner, loser, _, _) in sequence)
            {
                if (beaten.Contains((loser, winner))) continue;
                // Keep it, and close the "is above" relation over the new edge.
                var above = remaining.Where(r => string.Equals(r, winner, StringComparison.Ordinal) || beaten.Contains((r, winner))).ToList();
                var below = remaining.Where(r => string.Equals(r, loser, StringComparison.Ordinal) || beaten.Contains((loser, r))).ToList();
                foreach (var x in above)
                    foreach (var y in below)
                        beaten.Add((x, y));
            }

            takers.UnionWith(remaining.Where(r => !beaten.Any(b => string.Equals(b.Item2, r, StringComparison.Ordinal))));
        }

        foreach (var taker in takers)
        {
            EveryResolution(pairs, [.. remaining.Where(r => !string.Equals(r, taker, StringComparison.Ordinal))], seats - 1, [.. elected, taker], outcomes);
        }
    }

    private static IEnumerable<List<T>> Permutations<T>(List<T> items) =>
        items.Count <= 1
            ? [items]
            : items.SelectMany((item, i) =>
                Permutations(items.Where((_, j) => j != i).ToList()).Select(rest => (List<T>)[item, .. rest]));

    private static IEnumerable<List<T>> Product<T>(List<List<List<T>>> groups) =>
        groups.Count == 0
            ? [[]]
            : groups[0].SelectMany(first => Product(groups.Skip(1).ToList()).Select(rest => (List<T>)[.. first, .. rest]));

    // a over b 6 to 3, c over a 5 to 4, b over c 7 to 2.
    private static List<CountableBallot> CycleBallots() =>
    [
        .. Enumerable.Repeat(Ranked("a", "b", "c"), 4),
        .. Enumerable.Repeat(Ranked("b", "c", "a"), 3),
        .. Enumerable.Repeat(Ranked("c", "a", "b"), 2),
    ];

    private static ElectionCount Elect(
        List<CountableBallot> ballots, string[] options, int seats, HashSet<string>? excluded = null) =>
        AssemblyVoteCounting.Elect(AssemblyVoteCounting.CountPairs(ballots, options),
            AssemblyVoteCounting.CountSupport(ballots, options), options, seats, excluded ?? Set());

    private static AssemblyVoteCounting.ChainItem Item(
        string title, List<CountableBallot> ballots, string[] options, int seats) =>
        new(Title(title),
            new AssemblyVoteAudienceResult(ballots.Count, ballots.Count, null, null, null, AssemblyVoteVerdict.Passed, [],
                AssemblyVoteCounting.CountPairs(ballots, options), 0, AssemblyVoteCounting.CountSupport(ballots, options)),
            options, seats);

    private static ChainTitle Title(string title) => new(title, title);

    private static HashSet<string> Set(params string[] keys) => new(keys, StringComparer.Ordinal);

    private const AssemblyBallotChoice Yes = AssemblyBallotChoice.Yes;
    private const AssemblyBallotChoice No = AssemblyBallotChoice.No;
    private const AssemblyBallotChoice Abstain = AssemblyBallotChoice.Abstain;

    private static List<CountableBallot> Ballots(params AssemblyBallotChoice[] choices) =>
        choices.Select(c => new CountableBallot(c, null)).ToList();

    private static List<CountableBallot> Ballots(params CountableBallot[] ballots) =>
        [.. ballots];

    private static CountableBallot Ranked(params string[] ranking) =>
        new(AssemblyBallotChoice.Ranked, ranking);
}
