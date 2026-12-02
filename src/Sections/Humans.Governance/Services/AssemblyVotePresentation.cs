using System.Globalization;
using System.Text;
using Humans.Base.Extensions;
using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;
using NodaTime;

namespace Humans.Governance.Services;

internal static class AssemblyVotePresentation
{
    /// <summary>The resx key of an agenda item's ballot line, shared by the agenda page and its email.</summary>
    internal static string AgendaKindKey(AssemblyVoteKind kind, RequiredMajority majority) =>
        kind == AssemblyVoteKind.RankedChoice
            ? "Governance_Assembly_Kind_RankedChoice"
            : $"Governance_Assembly_Kind_YesNo_{majority}";

    /// <summary>
    /// The acta block: a plain-text summary the Secretary pastes into the minutes. Deliberately
    /// unlocalized and unstyled — it goes into a Spanish legal document, and the numbers are
    /// what statutes Art. 8.6 requires.
    /// </summary>
    internal static string BuildActa(
        AssemblyVote vote, AssemblyVoteResult result, string? closedByName, DateTimeZone orgZone,
        AssemblyElection? election = null)
    {
        var acta = new StringBuilder();
        var official = result.Official;

        // The counting result is keyed by option key; the acta is read by people, in the vote's
        // official culture like the title above it.
        string Label(string key) =>
            vote.Options.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.Ordinal))
                is { } option
                ? option.Label.Resolve(vote.OfficialCulture, vote.OfficialCulture)
                : key;

        acta.AppendLine(CultureInfo.InvariantCulture,
            $"Assembly vote: {vote.Title.Resolve(vote.OfficialCulture, vote.OfficialCulture)}");
        if (vote.AssemblyDate is { } date)
        {
            acta.AppendLine(CultureInfo.InvariantCulture, $"Assembly date: {date.ToInvariantDate()}");
        }

        acta.AppendLine(result.Method == AssemblyVoteMethod.RankedPairs
            ? string.Create(CultureInfo.InvariantCulture, $"Method: {result.Method}, seats: {vote.Seats ?? 1}")
            : string.Create(CultureInfo.InvariantCulture, $"Method: {result.Method}, majority required: {vote.RequiredMajority}"));
        acta.AppendLine(CultureInfo.InvariantCulture,
            $"Electorate: {official.RosterSize}; ballots cast: {official.BallotsCast}");

        if (official.YesNo is { } yesNo)
        {
            acta.AppendLine(CultureInfo.InvariantCulture,
                $"In favour: {yesNo.Yes}; against: {yesNo.No}; abstentions: {yesNo.Abstain}");
        }
        else if (official.Rounds is { Count: > 0 } rounds)
        {
            foreach (var round in rounds)
            {
                var counts = string.Join(", ", round.Counts.Select(kv => $"{Label(kv.Key)}: {kv.Value}"));
                var eliminated = round.EliminatedKey is null
                    ? string.Empty
                    : $"; eliminated: {Label(round.EliminatedKey)}";
                acta.AppendLine(CultureInfo.InvariantCulture,
                    $"Round {round.Number}: {counts}; exhausted: {round.Exhausted}{eliminated}");
            }

            if (official.WinnerKey is { } winnerKey)
            {
                acta.AppendLine(CultureInfo.InvariantCulture, $"Winning option: {Label(winnerKey)}");
            }
        }

        if (official.Pairs is { } pairs)
        {
            // An election has no casting vote: Art. 10.2 is for yes/no questions, so a tied
            // seat is recorded as tied and nothing more.
            AppendElection(acta, official, pairs, election, Label);
        }
        else
        {
            acta.AppendLine(CultureInfo.InvariantCulture, $"Result: {official.Verdict}");
        }

        if (official.Pairs is null && official.Verdict == AssemblyVoteVerdict.Tie)
        {
            acta.AppendLine("Tied. Under statutes Art. 10.2 the President of the Board casts the "
                            + "deciding vote; record it here.");
        }

        // In the association's own timezone, like every closing time the electorate was
        // shown. A UTC instant here reads two hours early in summer, and the acta is the
        // document the Secretary files.
        acta.AppendLine(vote.ClosedAt is { } closedAt
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Closed at: {ClosingLocal(closedAt, orgZone)} ({orgZone.Id})")
            : "Closed at: not recorded.");
        // The spec lists "who closed it" among the acta's contents, and this is the summary
        // the Secretary files: "an administrator" names nobody.
        acta.AppendLine(vote.ClosedByUserId is null
            ? "Closed automatically at the announced time."
            : closedByName is null
                ? "Closed by an administrator."
                : $"Closed by {closedByName}.");

        // No indicative line: the acta is the association's legal record of the binding vote,
        // and the spec keeps indicative ballots out of it. The results page shows them in
        // their own block, which is where an advisory number belongs.
        return acta.ToString();
    }

    private static void AppendElection(
        StringBuilder acta, AssemblyVoteAudienceResult official, IReadOnlyList<PairCount> pairs,
        AssemblyElection? election, Func<string, string> label)
    {
        string Names(IEnumerable<string> keys) => string.Join(", ", keys.Select(label));

        acta.AppendLine(CultureInfo.InvariantCulture, $"Abstentions: {official.Abstained ?? 0}");
        foreach (var support in official.Support ?? [])
        {
            acta.AppendLine(CultureInfo.InvariantCulture,
                $"{label(support.Key)}: {support.For} for, {support.Against} against");
        }

        foreach (var pair in pairs)
        {
            var (winner, loser, won, lost) = pair.PreferFirst >= pair.PreferSecond
                ? (pair.First, pair.Second, pair.PreferFirst, pair.PreferSecond)
                : (pair.Second, pair.First, pair.PreferSecond, pair.PreferFirst);
            var names = won == lost ? $"{label(winner)} and {label(loser)} level" : $"{label(winner)} over {label(loser)}";
            acta.AppendLine(CultureInfo.InvariantCulture, $"{names}: {won} to {lost}");
        }

        if (election?.WaitingFor is { } waiting)
        {
            acta.AppendLine(CultureInfo.InvariantCulture,
                $"Waiting for \"{waiting.Acta}\" to close: nobody is named elected yet.");
            return;
        }

        foreach (var branch in election?.Branches ?? [])
        {
            if (branch.Assumed.Count > 0)
            {
                acta.AppendLine(CultureInfo.InvariantCulture, $"If {string.Join("; ",
                    branch.Assumed.Select(a => $"{Names(a.Keys)} take(s) the tied seat in \"{a.Item.Acta}\""))}:");
            }

            foreach (var excluded in branch.Excluded)
            {
                acta.AppendLine(CultureInfo.InvariantCulture,
                    $"Left out, elected in \"{excluded.Item.Acta}\": {Names(excluded.Keys)}");
            }

            var count = branch.Count;
            if (count.NoMajority.Count > 0)
            {
                acta.AppendLine(CultureInfo.InvariantCulture,
                    $"Left out, not more for than against (Art. 11.2): {Names(count.NoMajority)}");
            }

            acta.AppendLine(CultureInfo.InvariantCulture,
                $"Elected: {(count.Elected.Count == 0 ? "nobody" : Names(count.Elected))}");
            if (count.TiedSeats > 0)
            {
                acta.AppendLine(CultureInfo.InvariantCulture,
                    $"Tied for {count.TiedSeats} seat(s): {Names(count.Tied)}. The count does not decide this.");
            }

            if (count.VacantSeats > 0)
            {
                acta.AppendLine(CultureInfo.InvariantCulture,
                    $"Vacant: {count.VacantSeats} seat(s), no one else has more for than against.");
            }
        }
    }

    /// <summary>
    /// The closing time in the association's own timezone, still unformatted: Email renders it
    /// under each recipient's culture, so the zone is decided here and the wording there.
    /// </summary>
    internal static LocalDateTime ClosingLocal(Instant closesAt, DateTimeZone orgZone) =>
        closesAt.InZone(orgZone).LocalDateTime;
}
