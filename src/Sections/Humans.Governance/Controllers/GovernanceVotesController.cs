using CsvHelper;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Base.Csv;
using Humans.Governance.Domain;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Governance.Controllers;

/// <summary>
/// The embargo on tally content while a vote is Open is enforced by
/// <see cref="IAssemblyVoteService"/>, not here.
/// </summary>
[Authorize]
[Route("Governance/Votes")]
internal sealed class GovernanceVotesController(
    IUserService userService,
    IAssemblyVoteService voteService,
    IStringLocalizer<GovernanceResource> localizer,
    ILogger<GovernanceVotesController> logger) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();

        var votes = await voteService.GetVotesForMemberAsync(userId);
        var startsAt = (await voteService.GetAssembliesAsync()).ToDictionary(a => a.Id, a => a.StartsAt);
        // Agenda items all share one backstop ClosesAt, so they sort by their meeting instead.
        Instant When(AssemblyVoteListItem v) =>
            v.GeneralAssemblyId is { } id && startsAt.TryGetValue(id, out var start) ? start : v.ClosesAt;

        var open = votes.Where(v => v.Status == AssemblyVoteStatus.Open).OrderBy(When).ThenBy(v => v.AgendaOrder);
        var rest = votes.Where(v => v.Status != AssemblyVoteStatus.Open).OrderByDescending(When).ThenBy(v => v.AgendaOrder);
        return View("~/Views/Governance/Votes/Index.cshtml", (IReadOnlyList<AssemblyVoteListItem>)[.. open, .. rest]);
    }

    [HttpGet("{voteId:guid}")]
    public async Task<IActionResult> Details(Guid voteId)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();

        var vote = await voteService.GetVoteForMemberAsync(voteId, userId);
        if (vote is null) return NotFound();

        var rankedOptions = vote.Kind == AssemblyVoteKind.RankedChoice
            ? BuildRankedOptionRows(vote)
            : [];

        return View(DetailsView, new AssemblyVoteDetailViewModel
        {
            Vote = vote,
            RankedOptions = rankedOptions
        });
    }

    /// <summary>The assembly's voting flow starts at the first open item without the viewer's ballot.</summary>
    [HttpGet("/Governance/Assembly/{assemblyId:guid}/Vote")]
    public async Task<IActionResult> Start(Guid assemblyId)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();
        if (await VotingAsync(assemblyId, userId) is not { } voting) return NotFound();
        if (voting.Steps.All.Count == 0) return LeaveFlow(voting, voteId: null);

        return voting.Steps.First() is { } step
            ? RedirectToAction(nameof(Item), new { assemblyId, voteId = step.VoteId })
            : RedirectToAction(nameof(Summary), new { assemblyId });
    }

    /// <summary><paramref name="recorded"/> names the item whose vote was just saved, for the confirmation bar.</summary>
    [HttpGet("/Governance/Assembly/{assemblyId:guid}/Vote/{voteId:guid}")]
    public async Task<IActionResult> Item(Guid assemblyId, Guid voteId, Guid? recorded)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();
        return await ItemViewAsync(assemblyId, voteId, userId, entered: null, recorded);
    }

    [HttpGet("/Governance/Assembly/{assemblyId:guid}/Vote/Summary")]
    public async Task<IActionResult> Summary(Guid assemblyId)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();
        if (await VotingAsync(assemblyId, userId) is not { } voting) return NotFound();

        var rows = new List<AssemblyVoteSummaryRow>();
        foreach (var (item, index) in voting.Agenda.Items.Select((item, index) => (item, index)))
        {
            if (item.Status == AssemblyVoteStatus.Draft) continue;
            if (await voteService.GetVoteForMemberAsync(item.VoteId, userId) is { } vote)
                rows.Add(new AssemblyVoteSummaryRow(index + 1, vote, voting.Steps.Find(item.VoteId) is not null));
        }

        if (!rows.Any(r => r.Vote.IsOnRoster)) return LeaveFlow(voting, voteId: null);
        return View("~/Views/Governance/Assembly/Summary.cshtml", new AssemblyVoteSummaryViewModel(voting.Agenda, voting.Steps, rows));
    }

    /// <summary>
    /// The embargo means this never learns whether the ballot changed the tally — it reports
    /// only whether the submission was accepted.
    /// </summary>
    [HttpPost("{voteId:guid}/Ballot")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Ballot(Guid voteId, AssemblyBallotFormViewModel model)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();
        if (voteId != model.VoteId) return NotFound();

        if (model.Choice == AssemblyBallotChoice.Ranked && !ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed ballot form for vote {VoteId} by {UserId}", voteId, userId);
            SetError(localizer["Governance_Votes_BallotInvalid"].Value);
            return await RedisplayBallotAsync(voteId, userId, model);
        }

        // Two options at the same rank is an ambiguous ballot, and it stops here: projecting
        // to keys would hide it from the service's duplicate-key check.
        if (model.HasDuplicateRanks())
        {
            SetError(localizer["Governance_Votes_BallotDuplicateRanks"].Value);
            return await RedisplayBallotAsync(voteId, userId, model);
        }

        // No choice posted at all is an empty ballot, not an affirmative one.
        if (model.Choice is not { } choice)
            return await RefuseAsync(voteId, userId, model);

        var outcome = await voteService.CastBallotAsync(voteId, userId, choice, model.ToRanking());

        return outcome switch
        {
            BallotSubmissionOutcome.Recorded => await RecordedAsync(voteId, userId, model.Flow),
            BallotSubmissionOutcome.NotFound => NotFound(),
            BallotSubmissionOutcome.NotOnRoster => Forbid(),
            BallotSubmissionOutcome.VoteNotOpen => await NotOpenAsync(voteId, userId, model.Flow),
            _ => await RefuseAsync(voteId, userId, model)
        };
    }

    /// <summary>In the flow the next item opens; on the vote page the page itself confirms.</summary>
    private async Task<IActionResult> RecordedAsync(Guid voteId, Guid userId, bool flow)
    {
        if (flow && await AssemblyOfAsync(voteId, userId) is { } assemblyId)
            return await NextStepAsync(assemblyId, voteId, userId);
        SetSuccess(localizer["Governance_Votes_BallotRecorded"].Value);
        return RedirectToAction(nameof(Details), new { voteId });
    }

    /// <summary>The Board stopped voting mid-flow: the member lands on their votes, where the closed item shows read-only.</summary>
    private async Task<IActionResult> NotOpenAsync(Guid voteId, Guid userId, bool flow)
    {
        SetError(localizer["Governance_Votes_BallotVoteNotOpen"].Value);
        return flow && await AssemblyOfAsync(voteId, userId) is { } assemblyId
            ? RedirectToAction(nameof(Summary), new { assemblyId })
            : RedirectToAction(nameof(Details), new { voteId });
    }

    private async Task<IActionResult> RefuseAsync(Guid voteId, Guid userId, AssemblyBallotFormViewModel model)
    {
        SetError(localizer["Governance_Votes_BallotInvalid"].Value);
        return model.Flow
            ? await RedisplayBallotAsync(voteId, userId, model)
            : RedirectToAction(nameof(Details), new { voteId });
    }

    private async Task<Guid?> AssemblyOfAsync(Guid voteId, Guid userId) =>
        (await voteService.GetVoteForMemberAsync(voteId, userId))?.GeneralAssemblyId;

    private async Task<IActionResult> NextStepAsync(Guid assemblyId, Guid voteId, Guid userId)
    {
        if (await VotingAsync(assemblyId, userId) is not { } voting) return NotFound();
        return voting.Steps.Next(voteId) is { } next
            ? RedirectToAction(nameof(Item), new { assemblyId, voteId = next.VoteId, recorded = voteId })
            : RedirectToAction(nameof(Summary), new { assemblyId });
    }

    private async Task<AssemblyVotingViewModel?> VotingAsync(Guid assemblyId, Guid userId)
    {
        var agenda = await voteService.GetAgendaAsync(assemblyId, IsViewerBoardOrAdmin());
        return agenda is null
            ? null
            : new AssemblyVotingViewModel(agenda, AssemblyVoteSteps.For(agenda, await voteService.GetVotesForMemberAsync(userId)));
    }

    /// <summary>
    /// <paramref name="entered"/> is a refused submission to show again; without it the screen shows the
    /// viewer's standing ballot.
    /// </summary>
    private async Task<IActionResult> ItemViewAsync(
        Guid assemblyId, Guid voteId, Guid userId, AssemblyVoteDetailViewModel? entered, Guid? recorded = null)
    {
        if (await VotingAsync(assemblyId, userId) is not { } voting) return NotFound();
        if (voting.Steps.Find(voteId) is null) return LeaveFlow(voting, voteId);

        var ballot = entered;
        if (ballot is null)
        {
            if (await voteService.GetVoteForMemberAsync(voteId, userId) is not { } vote) return NotFound();
            ballot = new AssemblyVoteDetailViewModel { Vote = vote, RankedOptions = BuildRankedOptionRows(vote) };
        }

        return View("~/Views/Governance/Assembly/Vote.cshtml", new AssemblyVoteItemViewModel
        {
            Agenda = voting.Agenda,
            Steps = voting.Steps,
            Ballot = ballot,
            Recorded = recorded is { } id && voting.Steps.Find(id) is { HasBallot: true } done ? done : null
        });
    }

    /// <summary>Back to the agenda, saying why when the item is this assembly's: not open, or not on its voter list.</summary>
    private RedirectToActionResult LeaveFlow(AssemblyVotingViewModel voting, Guid? voteId)
    {
        var items = voting.Agenda.Items.Where(i => voteId is null || i.VoteId == voteId).ToList();
        if (items.Any(i => i.Status == AssemblyVoteStatus.Open))
            SetInfo(localizer["Governance_Votes_NotOnRosterNotice"].Value);
        else if (items.Count > 0)
            SetInfo(localizer["Governance_Votes_BallotVoteNotOpen"].Value);
        return RedirectToAction(nameof(GovernanceController.Assembly), "Governance", new { assemblyId = voting.Agenda.Id });
    }

    [HttpGet("{voteId:guid}/Results")]
    public async Task<IActionResult> Results(Guid voteId)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();

        var results = await voteService.GetResultsAsync(voteId, userId, IsViewerBoardOrAdmin());
        if (results is null) return NotFound();

        return View("~/Views/Governance/Votes/Results.cshtml", results);
    }

    /// <summary>The same stored tally as <see cref="Results"/>, as a CSV of the YesNo counts, pair counts or IRV rounds.</summary>
    /// <remarks>
    /// Asks as a plain member even for Board or Admin: requesting disclosure would load every
    /// ballot and write an <c>AssemblyBallotsViewed</c> audit entry for a download that shows
    /// nobody's ballot.
    /// </remarks>
    [HttpGet("{voteId:guid}/Results.csv")]
    public async Task<IActionResult> ResultsCsv(Guid voteId)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();

        var results = await voteService.GetResultsAsync(voteId, userId, viewerIsBoardOrAdmin: false);
        if (results is null) return NotFound();

        var bytes = WriteResultsCsv(results);
        return File(bytes, "text/csv; charset=utf-8", $"vote-{voteId}-results.csv");
    }

    private const string DetailsView = "~/Views/Governance/Votes/Details.cshtml";

    private bool IsViewerBoardOrAdmin() => RoleChecks.IsAdminOrBoard(User);

    /// <summary>
    /// Re-renders with the ranks actually posted rather than redirecting to a GET that rebuilds
    /// from the stored ballot, so a voter fixing one duplicated rank keeps the rest of the order.
    /// </summary>
    private async Task<IActionResult> RedisplayBallotAsync(
        Guid voteId, Guid userId, AssemblyBallotFormViewModel model)
    {
        var vote = await voteService.GetVoteForMemberAsync(voteId, userId);
        if (vote is null) return NotFound();

        if (!vote.IsOnRoster)
        {
            logger.LogWarning("Rejected ballot form outside vote {VoteId} roster for {UserId}", voteId, userId);
            return Forbid();
        }

        var rows = BuildRankedOptionRows(vote);

        // Last row wins for a key posted twice: the form never does that, and a hand-built
        // POST that does gets one of its own answers back rather than an exception.
        var posted = new Dictionary<string, int?>(StringComparer.Ordinal);
        foreach (var row in model.RankedOptions)
        {
            if (!string.IsNullOrWhiteSpace(row.OptionKey))
                posted[row.OptionKey] = row.Selection;
        }

        foreach (var row in rows)
        {
            if (posted.TryGetValue(row.OptionKey, out var selection)) row.Selection = selection;
        }

        var entered = new AssemblyVoteDetailViewModel
        {
            Vote = vote,
            RankedOptions = rows,
            SelectedChoice = model.Choice
        };
        return model.Flow && vote.GeneralAssemblyId is { } assemblyId
            ? await ItemViewAsync(assemblyId, voteId, userId, entered)
            : View(DetailsView, entered);
    }

    private static IReadOnlyList<AssemblyRankedBallotOptionRow> BuildRankedOptionRows(AssemblyVoteDetail vote)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        if (vote.OwnBallot?.Ranking is { } ranking)
        {
            for (var i = 0; i < ranking.Count; i++)
            {
                ranks[ranking[i]] = i + 1;
            }
        }

        return vote.Options
            .OrderBy(o => o.Order)
            .Select(o => new AssemblyRankedBallotOptionRow
            {
                OptionKey = o.Key,
                Label = o.Label,
                Selection = ranks.TryGetValue(o.Key, out var rank) ? rank : null
            })
            .ToList();
    }

    /// <summary>In the downloader's culture, with authored option labels rather than storage keys.</summary>
    private byte[] WriteResultsCsv(AssemblyVoteResultsView results)
    {
        var optionLabels = results.Vote.Options.ToDictionary(
            o => o.Key, o => o.Label, StringComparer.Ordinal);

        string OptionLabel(string? key) =>
            key is null ? string.Empty
            : optionLabels.TryGetValue(key, out var label) ? label : key;

        // Authored order, matching the results page: the authored order is the documented
        // final elimination tie-break, so the columns follow it rather than the storage keys.
        var optionKeys = results.Vote.Options.OrderBy(o => o.Order).Select(o => o.Key).ToList();

        return HumansCsv.WriteBytes(csv =>
        {
            csv.WriteRow(Text("Governance_Votes_CsvVoteLabel"), results.Vote.Title);
            csv.WriteRow(Text("Governance_Votes_MethodLabel"), Text("Governance_Votes_Method_" + results.Result.Method));
            csv.WriteBlankLine();

            WriteAudienceCsv(csv, Text("Governance_Votes_OfficialRosterLabel"), results.Result.Official, OptionLabel, optionKeys);
            WriteElectionCsv(csv, results.Elections?.Official, OptionLabel);
            if (results.Result.Indicative is { } indicative)
            {
                csv.WriteBlankLine();
                WriteAudienceCsv(csv, Text("Governance_Votes_IndicativeRosterLabel"), indicative, OptionLabel, optionKeys);
                WriteElectionCsv(csv, results.Elections?.Indicative, OptionLabel);
            }
        });
    }

    private void WriteAudienceCsv(
        CsvWriter csv,
        string rosterLabel,
        AssemblyVoteAudienceResult audience,
        Func<string?, string> optionLabel,
        IReadOnlyList<string> optionKeys)
    {
        if (audience.Pairs is { } pairs)
        {
            // No verdict column: who is elected depends on the earlier agenda items, written below.
            csv.WriteRow(
                rosterLabel, audience.RosterSize,
                Text("Governance_Votes_BallotsCastLabel"), audience.BallotsCast);
            csv.WriteRow(Text("Governance_Votes_BallotTotals", audience.BallotsCast, audience.Abstained ?? 0));
            csv.WriteRow(
                Text("Governance_Votes_CsvCandidate"), Text("Governance_Votes_CsvFor"), Text("Governance_Votes_CsvAgainst"));
            foreach (var support in audience.Support ?? [])
                csv.WriteRow(optionLabel(support.Key), support.For, support.Against);
            csv.WriteRow(
                Text("Governance_Votes_CsvCandidate"), Text("Governance_Votes_CsvCandidate"),
                Text("Governance_Votes_CsvPreferFirst"), Text("Governance_Votes_CsvPreferSecond"));
            foreach (var pair in pairs)
                csv.WriteRow(optionLabel(pair.First), optionLabel(pair.Second), pair.PreferFirst, pair.PreferSecond);
            return;
        }

        csv.WriteRow(
            rosterLabel, audience.RosterSize,
            Text("Governance_Votes_BallotsCastLabel"), audience.BallotsCast,
            Text("Governance_Votes_VerdictLabel"), Text("Governance_Votes_Verdict_" + audience.Verdict));

        if (audience.YesNo is { } yesNo)
        {
            csv.WriteRow(
                Text("Governance_Votes_Choice_Yes"), Text("Governance_Votes_Choice_No"), Text("Governance_Votes_Choice_Abstain"));
            csv.WriteRow(yesNo.Yes, yesNo.No, yesNo.Abstain);
            return;
        }

        if (audience.Rounds is null) return;

        csv.WriteRow([
            Text("Governance_Votes_RoundColumnHeader"),
            .. optionKeys.Select(optionLabel),
            Text("Governance_Votes_ExhaustedLabel"),
            Text("Governance_Votes_EliminatedHeader"),
            Text("Governance_Votes_WinnerHeader")]);
        foreach (var round in audience.Rounds)
        {
            // Blank, not zero, for an eliminated option: zero would record nobody ranking it.
            // The results page leaves the same cell empty, and the CSV has to agree.
            var counts = optionKeys.Select(k => (object?)(round.Counts.TryGetValue(k, out var c) ? c : null));
            csv.WriteRow([
                round.Number, .. counts, round.Exhausted,
                optionLabel(round.EliminatedKey), optionLabel(round.WinnerKey)]);
        }
    }

    /// <summary>The same sentences as the results page's outcome and count, one per row.</summary>
    private void WriteElectionCsv(CsvWriter csv, AssemblyElection? election, Func<string?, string> optionLabel)
    {
        if (election is null) return;
        string Names(IEnumerable<string> keys) => string.Join(", ", keys.Select(optionLabel));

        if (election.WaitingFor is { } waitingFor) csv.WriteRow(Text("Governance_Votes_WaitingFor", waitingFor.Shown));
        foreach (var branch in election.Branches)
        {
            var count = branch.Count;
            foreach (var assumed in branch.Assumed)
                csv.WriteRow(Text("Governance_Votes_IfTakes", Names(assumed.Keys), assumed.Item.Shown));
            foreach (var excluded in branch.Excluded)
                csv.WriteRow(Text("Governance_Votes_LeftOut", excluded.Item.Shown, Names(excluded.Keys)));
            if (count.NoMajority.Count > 0)
                csv.WriteRow(Text("Governance_Votes_NoMajority", Names(count.NoMajority)));
            csv.WriteRow(Text("Governance_Votes_SeatsLabel"), count.Seats);
            csv.WriteRow([Text("Governance_Votes_ElectedLabel"), .. count.Elected.Select(optionLabel)]);
            if (count.TiedSeats > 0)
                csv.WriteRow(Text("Governance_Votes_SeatsTied", count.TiedSeats, Names(count.Tied)));
            if (count.VacantSeats > 0)
                csv.WriteRow(Text("Governance_Votes_SeatsVacant", count.VacantSeats));

            WriteStepsCsv(csv, count, optionLabel);
        }
    }

    /// <summary>The page's seat-by-seat steps, one per row, after the outcome.</summary>
    private void WriteStepsCsv(CsvWriter csv, ElectionCount count, Func<string?, string> optionLabel)
    {
        string Names(IEnumerable<string> keys) => string.Join(", ", keys.Select(optionLabel));

        foreach (var step in count.Steps)
        {
            var seat = Text("Governance_Votes_SeatHeading", step.Seat);
            foreach (var l in step.Locks)
            {
                var mark = Text(l.Kept ? "Governance_Votes_StepKept" : "Governance_Votes_StepSkipped");
                if (l.LevelStrength) mark += "; " + Text("Governance_Votes_StepLevel");
                csv.WriteRow(seat, Text("Governance_Votes_StepWin",
                    optionLabel(l.Winner), optionLabel(l.Loser), l.Margin, l.For, l.Against), mark);
            }
            csv.WriteRow(seat, step.NeedsTieBreak
                ? Text("Governance_Votes_StepUnbeaten", Names(step.Unbeaten)) + " " + Text("Governance_Votes_StepOneOrder")
                : Text("Governance_Votes_StepTakes", optionLabel(step.Unbeaten[0]), step.Seat));
            if (step.NeedsTieBreak && step.Seat < count.Seats)
                csv.WriteRow(Text("Governance_Votes_LaterSeats", step.Seat));
        }
        if (count.EveryOrderRuns > 0)
            csv.WriteRow(Text("Governance_Votes_TieBreakEveryOrder", count.EveryOrderRuns));
        else if (count.Steps.Any(s => s.NeedsTieBreak))
            csv.WriteRow(Text("Governance_Votes_TieBreakTooMany", AssemblyVoteCounting.MaxEveryOrderCandidates));
    }

    private string Text(string key) => localizer[key].Value;

    private string Text(string key, params object[] args) => localizer[key, args].Value;
}
