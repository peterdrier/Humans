using Humans.Base.Extensions;
using Humans.Governance.Data;
using Humans.Governance.Domain;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NodaTime;

namespace Humans.Governance.Models;

/// <summary>General Assembly create/edit form; the edit page also lists the agenda and the announce form.</summary>
internal sealed class GeneralAssemblyFormViewModel
{
    /// <summary>Null on the create form; set on edit.</summary>
    public Guid? AssemblyId { get; set; }

    /// <summary>Posted as org-zone local time; converted to an <see cref="Instant"/> in <see cref="ToDraft"/>.</summary>
    [BindRequired]
    public LocalDateTime StartsAt { get; set; }

    public string Location { get; set; } = string.Empty;

    public Dictionary<string, string> Intro { get; set; } = [];

    /// <summary>The agenda shown under the edit form; filled by the controller, never posted.</summary>
    [BindNever]
    public GeneralAssemblyAgenda? Agenda { get; set; }

    /// <summary>Roster and ballot counts of each agenda item, by vote id; filled by the controller, never posted.</summary>
    [BindNever]
    public IReadOnlyDictionary<Guid, AssemblyVoteParticipation> Participation { get; set; } = new Dictionary<Guid, AssemblyVoteParticipation>();

    /// <summary>Ballots still holding a choice and when they may be shredded; filled by the controller, never posted.</summary>
    [BindNever]
    public BallotShred? Shred { get; set; }

    public IReadOnlyList<string> Cultures { get; } = CultureCatalog.SupportedCultureCodes;

    public GeneralAssemblyDraft ToDraft(DateTimeZone orgZone) =>
        new(StartsAt.InZoneLeniently(orgZone).ToInstant(), Location, Intro);

    public static GeneralAssemblyFormViewModel FromDraft(Guid assemblyId, GeneralAssemblyDraft draft, DateTimeZone orgZone)
    {
        return new GeneralAssemblyFormViewModel
        {
            AssemblyId = assemblyId,
            StartsAt = draft.StartsAt.InZone(orgZone).LocalDateTime,
            Location = draft.Location,
            Intro = new Dictionary<string, string>(draft.Intro, StringComparer.OrdinalIgnoreCase),
        };
    }
}

/// <summary>An assembly with the viewer's voting steps: the assembly card, the agenda page and its vote button.</summary>
internal sealed record AssemblyVotingViewModel(GeneralAssemblyAgenda Agenda, AssemblyVoteSteps Steps);

/// <summary>One step of the voting flow; <see cref="Recorded"/> is the step whose vote was just saved.</summary>
internal sealed class AssemblyVoteItemViewModel
{
    public required GeneralAssemblyAgenda Agenda { get; init; }
    public required AssemblyVoteSteps Steps { get; init; }
    public required AssemblyVoteDetailViewModel Ballot { get; init; }
    public AssemblyVoteStep? Recorded { get; init; }
}

/// <summary>A non-draft agenda item on "Your votes", with the viewer's own ballot only.</summary>
internal sealed record AssemblyVoteSummaryRow(int Number, AssemblyVoteDetail Vote, bool IsStep);

internal sealed record AssemblyVoteSummaryViewModel(
    GeneralAssemblyAgenda Agenda, AssemblyVoteSteps Steps, IReadOnlyList<AssemblyVoteSummaryRow> Rows);

/// <summary>The admin list of assemblies in time order; those from earlier days sit in a collapsed archive.</summary>
internal sealed record GeneralAssemblyListViewModel(
    IReadOnlyList<GeneralAssemblyListItem> Current,
    IReadOnlyList<GeneralAssemblyListItem> Archive);

/// <summary>What a closed agenda item decided, as the cards and the results page name it.</summary>
internal enum AssemblyItemOutcome
{
    /// <summary>Not decided: the item is a draft or still open.</summary>
    None = 0,
    Passed = 1,
    NotPassed = 2,
    Tied = 3,
    Elected = 4,
    NobodyElected = 5,
    Cancelled = 6,
}

/// <summary>
/// One agenda item with its totals (closed items only) and outcome. <paramref name="Elected"/> holds the
/// elected candidates' labels in seat order when the outcome is <see cref="AssemblyItemOutcome.Elected"/>.
/// </summary>
internal sealed record AssemblyItemResult(
    int Number,
    GeneralAssemblyAgendaItem Item,
    AssemblyVoteResultsView? Result,
    AssemblyItemOutcome Outcome,
    IReadOnlyList<string> Elected)
{
    public static AssemblyItemResult For(int number, GeneralAssemblyAgendaItem item, AssemblyVoteResultsView? result)
    {
        if (item.Status == AssemblyVoteStatus.Cancelled) return new(number, item, null, AssemblyItemOutcome.Cancelled, []);
        if (result is null) return new(number, item, null, AssemblyItemOutcome.None, []);

        var official = result.Result.Official;
        string Label(string key) => result.Vote.Options.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.Ordinal))?.Label ?? key;
        AssemblyItemResult With(AssemblyItemOutcome outcome, IReadOnlyList<string>? elected = null) =>
            new(number, item, result, outcome, elected ?? []);

        switch (result.Result.Method)
        {
            case AssemblyVoteMethod.YesNo:
                return With(official.Verdict switch
                {
                    AssemblyVoteVerdict.Passed => AssemblyItemOutcome.Passed,
                    AssemblyVoteVerdict.Failed => AssemblyItemOutcome.NotPassed,
                    _ => AssemblyItemOutcome.Tied,
                });
            case AssemblyVoteMethod.InstantRunoff:
                return official.WinnerKey is { } winner ? With(AssemblyItemOutcome.Elected, [Label(winner)])
                    : With(official.Verdict == AssemblyVoteVerdict.Tie ? AssemblyItemOutcome.Tied : AssemblyItemOutcome.NobodyElected);
        }

        // Ranked pairs: an outcome that still hangs on an earlier tie is a tie here too.
        if (ElectionCount(result) is not { } count || count.TiedSeats > 0) return With(AssemblyItemOutcome.Tied);
        return count.Elected.Count > 0
            ? With(AssemblyItemOutcome.Elected, [.. count.Elected.Select(Label)])
            : With(AssemblyItemOutcome.NobodyElected);
    }

    /// <summary>The official count of a ranked-pairs item when it stands on its own; null while it depends on an earlier tie.</summary>
    private static ElectionCount? ElectionCount(AssemblyVoteResultsView result) =>
        result.Elections?.Official is { WaitingFor: null, Branches: [var only] } ? only.Count : null;

    /// <summary>
    /// Each seat's winner against every candidate still in at that seat, when every seat went to one unbeaten
    /// candidate; with no one to beat when every candidate left was elected without a count. Null otherwise (a tied
    /// or vacant seat, a count waiting on an earlier tie): those keep the count's own sentences.
    /// </summary>
    public IReadOnlyList<SeatWin>? SeatWins()
    {
        if (Result is null || ElectionCount(Result) is not { } count || count.TiedSeats > 0 || count.VacantSeats > 0)
            return null;

        if (count.Steps.Count == 0 && count.Elected.Count == count.Seats)
            return [.. count.Elected.Select((key, i) => new SeatWin(i + 1, key, []))];

        if (Result.Result.Official.Pairs is not { } pairs || count.Candidates.Count <= count.Seats
            || count.Steps.Count != count.Seats || count.Steps.Any(s => s.NeedsTieBreak))
        {
            return null;
        }

        var still = count.Candidates.ToList();
        var wins = new List<SeatWin>();
        foreach (var step in count.Steps)
        {
            var winner = step.Unbeaten[0];
            still.Remove(winner);
            var against = still.Select(other => Between(pairs, winner, other)).ToList();
            if (against.Any(a => a is null)) return null;
            wins.Add(new SeatWin(step.Seat, winner, [.. against.OfType<OneOnOne>()]));
        }

        return wins;
    }

    /// <summary><paramref name="first"/> against <paramref name="second"/> from the stored pair counts; null when not counted.</summary>
    public static OneOnOne? Between(IEnumerable<PairCount> pairs, string first, string second)
    {
        foreach (var pair in pairs)
        {
            if (string.Equals(pair.First, first, StringComparison.Ordinal) && string.Equals(pair.Second, second, StringComparison.Ordinal)) return new(second, pair.PreferFirst, pair.PreferSecond);
            if (string.Equals(pair.First, second, StringComparison.Ordinal) && string.Equals(pair.Second, first, StringComparison.Ordinal)) return new(second, pair.PreferSecond, pair.PreferFirst);
        }

        return null;
    }
}

/// <summary>One elected person, with their one-on-one counts against the candidates still in when their seat was counted.</summary>
internal sealed record SeatWin(int Seat, string Winner, IReadOnlyList<OneOnOne> Against);

/// <summary><paramref name="Ahead"/> ballots ranked the candidate above <paramref name="Other"/>, <paramref name="Behind"/> the reverse.</summary>
internal sealed record OneOnOne(string Other, int Ahead, int Behind);

/// <summary>
/// An assembly's results: the results page and the "Results are in" card. <see cref="WasOnRoster"/> offers
/// the viewer their own votes.
/// </summary>
internal sealed record AssemblyResultsViewModel(AssemblyResults Results, bool WasOnRoster)
{
    public static AssemblyResultsViewModel For(AssemblyResults results, IEnumerable<AssemblyVoteListItem> mine) =>
        new(results, mine.Any(v => v.GeneralAssemblyId == results.Agenda.Id && v.IsOnRoster));

    public GeneralAssemblyAgenda Agenda => Results.Agenda;

    public IReadOnlyList<AssemblyItemResult> Items { get; } =
        [.. Results.Agenda.Items.Select((item, i) => AssemblyItemResult.For(i + 1, item, Results.Results.GetValueOrDefault(item.VoteId)))];
}

/// <summary>The cards for the assemblies on /Governance and the home page: upcoming or voting, then recent results.</summary>
internal sealed record AssemblyCardsViewModel(
    IReadOnlyList<AssemblyVotingViewModel> Upcoming, IReadOnlyList<AssemblyResultsViewModel> Recent);

/// <summary>An assembly state shown as a badge.</summary>
internal enum AssemblyFlag
{
    NotAnnounced,
    VotingOpen,
    ResultsIn,
}

/// <summary>Whether the viewer has voted on an item, shown as a badge.</summary>
internal enum BallotFlag
{
    Voted,
    NotVoted,
}
