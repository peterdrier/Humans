using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Email.Contracts;
using Humans.Governance.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Governance.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Governance.Tests.Services;

public sealed class GeneralAssemblyTests : IDisposable
{
    private readonly AssemblyVoteServiceFixture _fx = new();
    private readonly Guid _actorId = Guid.NewGuid();

    public void Dispose() => _fx.Dispose();

    [HumansFact]
    public async Task GetAgendaAsync_UnannouncedForMember_ReturnsNull()
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Budget", 1);

        (await _fx.Service.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: false)).Should().BeNull();
    }

    [HumansFact]
    public async Task GetUpcomingAgendasAsync_Member_ListsAnnouncedOnly()
    {
        await CreateAssemblyAsync();
        var announced = await CreateAssemblyAsync();
        await _fx.Service.AnnounceAsync(announced, IndicativeAudience.None, _actorId);

        (await _fx.Service.GetUpcomingAgendasAsync(viewerIsBoardOrAdmin: false))
            .Select(a => a.Id).Should().Equal(announced);
    }

    [HumansFact]
    public async Task GetUpcomingAgendasAsync_Board_ListsAllSoonestFirst()
    {
        var later = await CreateAssemblyAsync(AssemblyStart + Duration.FromDays(3));
        var sooner = await CreateAssemblyAsync();

        (await _fx.Service.GetUpcomingAgendasAsync(viewerIsBoardOrAdmin: true))
            .Select(a => a.Id).Should().Equal(sooner, later);
    }

    [HumansFact]
    public async Task GetUpcomingAgendasAsync_StartedWithOpenItem_StaysListed()
    {
        var assemblyId = await CreateAssemblyAsync();
        var itemId = await AddItemAsync(assemblyId, "Budget", 1);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == itemId);
        stored.Status = AssemblyVoteStatus.Open;
        await _fx.Db.SaveChangesAsync();
        _fx.Db.ChangeTracker.Clear();
        _fx.Clock.Advance(Duration.FromDays(15) + Duration.FromHours(1));

        (await _fx.Service.GetUpcomingAgendasAsync(viewerIsBoardOrAdmin: false))
            .Select(a => a.Id).Should().Equal(assemblyId);
    }

    [HumansFact]
    public async Task GetAgendaAsync_Announced_ListsDraftsInAgendaOrder()
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Statutes", 2);
        await AddItemAsync(assemblyId, "Election", 1);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);

        var agenda = await _fx.Service.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: false);

        agenda!.Items.Select(i => (i.Title, i.Status)).Should().Equal(
            ("Election", AssemblyVoteStatus.Draft), ("Statutes", AssemblyVoteStatus.Draft));
    }

    [HumansFact]
    public async Task AnnounceAsync_DefaultAudience_MailsOfficialRosterOnly()
    {
        var (asociado, _) = StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();

        var (result, recipients) = await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);

        result.Should().Be(AssemblyVoteActionResult.Ok);
        recipients.Should().Be(1);
        SentMessages().Should().ContainSingle().Which.UserId.Should().Be(asociado);
        await _fx.Audit.Received(1).LogAsync(
            GovernanceAuditActions.GeneralAssemblyAnnounced, Arg.Any<string>(), assemblyId, Arg.Any<string>(), _actorId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AnnounceAsync_UnchangedRepress_ReusesDeliveryId()
    {
        StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Budget", 1);

        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);

        // The outbox keeps one row per delivery id, so the second press mails nobody again.
        SentMessages().Select(m => m.DeliveryId).Should().HaveCount(2).And.OnlyContain(id => id == SentMessages()[0].DeliveryId);
    }

    [HumansFact]
    public async Task MailVotingOpenedToAsync_DraftItems_OpensNothing()
    {
        var (asociado, _) = StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Budget", 1);

        var address = await _fx.Service.MailVotingOpenedToAsync(assemblyId, asociado);

        address.Should().NotBeNull();
        SentMessages().Should().ContainSingle().Which.HtmlBody.Should().Contain("Budget");
        (await _fx.Service.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: true))!.Items
            .Should().OnlyContain(i => i.Status == AssemblyVoteStatus.Draft);
    }

    [HumansFact]
    public async Task MailAnnouncementToAsync_OneMember_LeavesAgendaUnpublished()
    {
        var (asociado, _) = StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Budget", 1);

        var address = await _fx.Service.MailAnnouncementToAsync(assemblyId, asociado);

        address.Should().NotBeNull();
        (await _fx.Service.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: false)).Should().BeNull();

        // The trial copy carries no delivery id of the real send, so Announce still mails this member.
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);
        SentMessages().Should().HaveCount(2);
        SentMessages()[0].DeliveryId.Should().BeNull();
        SentMessages()[1].DeliveryId.Should().NotBeNull();
        SentMessages()[0].HtmlBody.Should().Be(SentMessages()[1].HtmlBody);
    }

    [HumansFact]
    public async Task OpenAsync_RankedChoiceNoOptions_ReturnsInvalid()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft, kind: AssemblyVoteKind.RankedChoice, options: []);

        (await _fx.Service.OpenAsync(vote.Id, _actorId)).Result.Should().Be(AssemblyVoteActionResult.Invalid);
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierItemOpen_NamesNoWinners()
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(vocales, _actorId);

        var results = await _fx.Service.GetResultsAsync(vocales);

        results!.Elections!.Official.WaitingFor!.Shown.Should().Be("Secretary");
        results.Elections.Official.Branches.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetPastAssembliesAsync_ItemStillOpen_ListsNothing()
    {
        var (secretary, _) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);

        (await _fx.Service.GetPastAssembliesAsync(viewerIsBoardOrAdmin: true)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetPastAssembliesAsync_AllClosed_ResultsNewForTwoWeeks()
    {
        var (secretary, vocales) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);

        (await _fx.Service.GetPastAssembliesAsync(viewerIsBoardOrAdmin: true))
            .Should().ContainSingle().Which.ResultsAreNew.Should().BeTrue();
        _fx.Clock.Advance(Duration.FromDays(15));
        (await _fx.Service.GetPastAssembliesAsync(viewerIsBoardOrAdmin: true))
            .Should().ContainSingle().Which.ResultsAreNew.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetAssemblyResultsAsync_OpenItem_HasNoTotals()
    {
        var (secretary, _) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);

        var results = await _fx.Service.GetAssemblyResultsAsync(_startedAssembly, viewerIsBoardOrAdmin: true);

        results!.Results.Keys.Should().Equal(secretary);
    }

    [HumansFact]
    public async Task GetAssemblyResultsAsync_VoterAsks_ShowsNoBallot()
    {
        var (secretary, vocales) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);

        var results = await _fx.Service.GetAssemblyResultsAsync(_startedAssembly, viewerIsBoardOrAdmin: true);

        results!.Results.Values.Should().HaveCount(2)
            .And.OnlyContain(r => r.Vote.OwnBallot == null && !r.Vote.IsOnRoster);
    }

    [HumansFact]
    public async Task SeatWins_OneUnbeatenWinner_PairsWinnerWithEachOther()
    {
        var (secretary, vocales) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);
        var results = await _fx.Service.GetAssemblyResultsAsync(_startedAssembly, viewerIsBoardOrAdmin: true);
        var view = new AssemblyResultsViewModel(results!, WasOnRoster: false);

        view.Items[0].Outcome.Should().Be(AssemblyItemOutcome.Elected);
        view.Items[0].SeatWins().Should().ContainSingle().Which.Against
            .Should().Equal(new OneOnOne("ben", 2, 1), new OneOnOne("carla", 2, 1));
        // Vocales: two seats, two candidates left. Both elected, nobody to beat.
        view.Items[1].SeatWins().Should().HaveCount(2).And.OnlyContain(w => w.Against.Count == 0);
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierItemClosed_LeavesOutItsWinner()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);

        var results = await _fx.Service.GetResultsAsync(vocales);

        results!.Result.Method.Should().Be(AssemblyVoteMethod.RankedPairs);
        results.Result.Official.Pairs.Should().Contain(new PairCount("ana", "ben", 2, 1));
        results.Result.Official.Support.Should().Contain(new CandidateSupport("ana", 3, 0));
        var branch = results.Elections!.Official.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Should().ContainSingle().Which.Should().BeEquivalentTo(new ChainExclusion(new ChainTitle("Secretary", "Secretary"), ["ana"]));
        branch.Count.Elected.Should().Equal("ben", "carla");
        results.ActaText.Should().Contain("Left out, elected in \"Secretary\": ana")
            .And.NotContain("Art. 10.2");
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierItemCancelled_IsSkipped()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.CancelAsync(secretary, "Postponed", _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);

        var results = await _fx.Service.GetResultsAsync(vocales);

        var branch = results!.Elections!.Official.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Should().BeEmpty();
        branch.Count.Elected.Should().Equal("ana", "ben");
    }

    [HumansFact]
    public async Task GetResultsAsync_StoredInstantRunoffResult_StillReads()
    {
        var vote = await _fx.AddVoteAsync(
            AssemblyVoteStatus.Closed, AssemblyVoteKind.RankedChoice, options: [("a", 0), ("b", 1)]);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id);
        stored.ResultJson = """
            {"Official":{"RosterSize":3,"BallotsCast":3,"YesNo":null,
            "Rounds":[{"Number":1,"Counts":{"a":2,"b":1},"Exhausted":0,"EliminatedKey":null,"WinnerKey":"a"}],
            "WinnerKey":"a","Verdict":"Passed","Notes":[]},
            "Indicative":null,"Method":"InstantRunoff","ComputedAt":"2026-09-01T10:00:00Z"}
            """;
        await _fx.Db.SaveChangesAsync();

        var results = await _fx.Service.GetResultsAsync(vote.Id);

        results!.Result.Official.WinnerKey.Should().Be("a");
        results.Result.Official.Pairs.Should().BeNull();
        results.Elections.Should().BeNull();
        results.ActaText.Should().Contain("Winning option: a");
    }

    [HumansFact]
    public async Task GetResultsAsync_LaterItemWinner_IsNotLeftOut()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);

        var results = await _fx.Service.GetResultsAsync(secretary);

        var branch = results!.Elections!.Official.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Should().BeEmpty();
        branch.Count.Elected.Should().Equal("ana");
    }

    [HumansFact]
    public async Task GetResultsAsync_OtherAssemblyItem_IsNotInChain()
    {
        var secretary = await AddElectionAsync(await CreateAssemblyAsync(), "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(await CreateAssemblyAsync(), "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);

        var results = await _fx.Service.GetResultsAsync(vocales);

        var branch = results!.Elections!.Official.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Should().BeEmpty();
        branch.Count.Elected.Should().Equal("ana", "ben");
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierItemDraft_WaitsRatherThanSkips()
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Draft);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(vocales, _actorId);

        var results = await _fx.Service.GetResultsAsync(vocales);

        results!.Elections!.Official.WaitingFor!.Shown.Should().Be("Secretary");
        results.Elections.Official.Branches.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetResultsAsync_EachAudience_LeavesOutItsOwnEarlierWinners()
    {
        // Officially Secretary elects ana; indicatively carla.
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open, indicative: CarlaFirst);
        var vocal = await AddElectionAsync(assemblyId, "Vocal", 2, 1, AssemblyVoteStatus.Open, indicative: CarlaFirst);
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocal, _actorId);

        var elections = (await _fx.Service.GetResultsAsync(vocal))!.Elections!;

        elections.Official.Branches.Single().Excluded.Single().Keys.Should().Equal("ana");
        elections.Indicative!.Branches.Single().Excluded.Single().Keys.Should().Equal("carla");
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierWithoutIndicative_LendsOfficialWinners()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocal = await AddElectionAsync(assemblyId, "Vocal", 2, 1, AssemblyVoteStatus.Open, indicative: CarlaFirst);
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocal, _actorId);

        var elections = (await _fx.Service.GetResultsAsync(vocal))!.Elections!;

        elections.Indicative!.Branches.Single().Excluded.Single().Keys.Should().Equal("ana");
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierStoredInstantRunoffWinner_IsLeftOut()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Closed);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == secretary);
        stored.ResultJson = """
            {"Official":{"RosterSize":3,"BallotsCast":3,"YesNo":null,
            "Rounds":[{"Number":1,"Counts":{"ana":1,"ben":2,"carla":0},"Exhausted":0,"EliminatedKey":null,"WinnerKey":"ben"}],
            "WinnerKey":"ben","Verdict":"Passed","Notes":[]},
            "Indicative":null,"Method":"InstantRunoff","ComputedAt":"2026-09-01T10:00:00Z"}
            """;
        await _fx.Db.SaveChangesAsync();
        _fx.Db.ChangeTracker.Clear();
        var vocal = await AddElectionAsync(assemblyId, "Vocal", 2, 1, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(vocal, _actorId);

        var results = await _fx.Service.GetResultsAsync(vocal);

        var branch = results!.Elections!.Official.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Single().Keys.Should().Equal("ben");
        branch.Count.Elected.Should().Equal("ana");
    }

    [HumansFact]
    public async Task UpdateDraftAsync_RankedMovedBeforeClosedRankedItem_IsRefused()
    {
        var assemblyId = await CreateAssemblyAsync();
        var (id, _) = await _fx.Service.CreateDraftAsync(RankedDraft(assemblyId, 3), _actorId);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(vocales, _actorId);

        var result = await _fx.Service.UpdateDraftAsync(id!.Value, RankedDraft(assemblyId, 1), _actorId);

        result.Should().Be(AssemblyVoteActionResult.ChainLocked);
        (await _fx.Service.GetDraftAsync(id.Value))!.AgendaOrder.Should().Be(3);
    }

    [HumansFact]
    public async Task OpenAsync_RankedBeforeOpenRankedItem_IsRefused()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Draft);
        await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);

        (await _fx.Service.OpenAsync(secretary, _actorId)).Result.Should().Be(AssemblyVoteActionResult.ChainLocked);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenAsync_EarlierRankedDraft_BlocksUnlessCancelled(bool cancelled)
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddElectionAsync(assemblyId, "Secretary", 1, 1, cancelled ? AssemblyVoteStatus.Cancelled : AssemblyVoteStatus.Draft);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Draft);

        var (result, earlier) = await _fx.Service.OpenAsync(vocales, _actorId);

        (result == AssemblyVoteActionResult.ChainWaiting).Should().Be(!cancelled);
        earlier.Should().Be(cancelled ? null : "Secretary");
    }

    [HumansFact]
    public async Task OpenAsync_RankedWithBlankAgendaOrder_IsRefused()
    {
        var secretary = await AddElectionAsync(await CreateAssemblyAsync(), "Secretary", null, 1, AssemblyVoteStatus.Draft);

        (await _fx.Service.OpenAsync(secretary, _actorId)).Result.Should().Be(AssemblyVoteActionResult.ChainOrderUnclear);
    }

    [HumansFact]
    public async Task OpenAsync_RankedSharingAgendaOrder_IsRefused()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Draft);
        await AddElectionAsync(assemblyId, "Vocales", 1, 2, AssemblyVoteStatus.Draft);

        (await _fx.Service.OpenAsync(secretary, _actorId)).Result.Should().Be(AssemblyVoteActionResult.ChainOrderUnclear);
    }

    [HumansFact]
    public async Task OpenAsync_SameMemberUnderTwoKeys_IsRefused()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Draft);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Draft);
        var member = Guid.NewGuid();
        await LinkAsync(secretary, "ana", member);
        await LinkAsync(vocales, "ben", member);

        (await _fx.Service.OpenAsync(secretary, _actorId)).Result.Should().Be(AssemblyVoteActionResult.CandidateUnderTwoKeys);
    }

    [HumansFact]
    public async Task OpenAsync_KeyLinkedToTwoMembers_IsRefused()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Draft);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Draft);
        await LinkAsync(secretary, "ana", Guid.NewGuid());
        await LinkAsync(vocales, "ana", Guid.NewGuid());

        (await _fx.Service.OpenAsync(secretary, _actorId)).Result.Should().Be(AssemblyVoteActionResult.KeyForTwoCandidates);
    }

    [HumansFact]
    public async Task OpenAsync_KeyUnlinkedInOtherItem_Opens()
    {
        StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Draft);
        await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Draft);
        await LinkAsync(secretary, "ana", Guid.NewGuid());

        (await _fx.Service.OpenAsync(secretary, _actorId)).Result.Should().Be(AssemblyVoteActionResult.Ok);
    }

    [HumansTheory]
    [InlineData("ana ben carla|ana ben carla|ben carla ana", "Passed")]
    [InlineData("ana|ben|carla", "Failed")]
    [InlineData("ana ben|ben ana", "Tie")]
    public async Task StopAsync_RankedResult_StoresItsStandAloneVerdict(string ballots, string verdict)
    {
        var vote = await AddElectionAsync(await CreateAssemblyAsync(), "Secretary", 1, 1, AssemblyVoteStatus.Open,
            official: [.. ballots.Split('|').Select(b => b.Split(' '))]);
        await _fx.Service.StopAsync(vote, _actorId);

        var results = await _fx.Service.GetResultsAsync(vote);

        results!.Result.Official.Verdict.ToString().Should().Be(verdict);
    }

    [HumansFact]
    public async Task CreateDraftAsync_AgendaItem_ClosesAtAssemblyBackstop()
    {
        var id = await AddItemAsync(await CreateAssemblyAsync(), "Budget", 1);

        (await _fx.Service.GetDraftAsync(id))!.ClosesAt.Should().Be(AssemblyStart + AssemblyVoteService.AgendaItemBackstop);
    }

    [HumansFact]
    public async Task UpdateAssemblyAsync_StartMoved_MovesDraftItemsClosesAt()
    {
        var assemblyId = await CreateAssemblyAsync();
        var draft = await AddItemAsync(assemblyId, "Budget", 1);
        var moved = AssemblyStart + Duration.FromDays(3);

        await _fx.Service.UpdateAssemblyAsync(
            assemblyId, new GeneralAssemblyDraft(moved, "Online", new Dictionary<string, string>(StringComparer.Ordinal)), _actorId);

        (await _fx.Service.GetDraftAsync(draft))!.ClosesAt.Should().Be(moved + AssemblyVoteService.AgendaItemBackstop);
    }

    [HumansFact]
    public async Task OpenAsync_AgendaItem_SendsNoEmail()
    {
        StubTwoTiers();
        var id = await AddItemAsync(await CreateAssemblyAsync(), "Budget", 1);

        (await _fx.Service.OpenAsync(id, _actorId)).Result.Should().Be(AssemblyVoteActionResult.Ok);

        SentMessages().Should().BeEmpty();
    }

    [HumansFact]
    public async Task OpenAgendaAsync_BoardOnlyNotAnnounced_OpensNothing()
    {
        var assemblyId = await CreateAssemblyAsync();
        var item = await AddItemAsync(assemblyId, "Budget", 1);

        var (result, _, _, opened) = await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: true, _actorId);

        result.Should().Be(AssemblyVoteActionResult.NotAnnounced);
        opened.Should().Be(0);
        (await StatusOfAsync(item)).Should().Be(AssemblyVoteStatus.Draft);
    }

    [HumansFact]
    public async Task OpenAgendaAsync_ItemRefused_OpensEarlierItemsThenStops()
    {
        StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        var last = await AddItemAsync(assemblyId, "Statutes", 3);
        var first = await AddItemAsync(assemblyId, "Budget", 1);
        await _fx.Service.CreateDraftAsync(RankedDraft(assemblyId, 2), _actorId);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);

        var (result, refused, _, opened) = await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: false, _actorId);

        result.Should().Be(AssemblyVoteActionResult.Invalid);
        refused.Should().Be("Treasurer");
        opened.Should().Be(1);
        (await StatusOfAsync(first)).Should().Be(AssemblyVoteStatus.Open);
        (await StatusOfAsync(last)).Should().Be(AssemblyVoteStatus.Draft);
    }

    [HumansFact]
    public async Task OpenAgendaAsync_NotAnnounced_PublishesWithOneEmail()
    {
        var (asociado, _) = StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        var item = await AddItemAsync(assemblyId, "Budget", 1);

        var (result, _, _, _) = await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: false, _actorId);

        result.Should().Be(AssemblyVoteActionResult.Ok);
        (await StatusOfAsync(item)).Should().Be(AssemblyVoteStatus.Open);
        (await _fx.Service.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: false)).Should().NotBeNull();
        SentMessages().Should().ContainSingle().Which.UserId.Should().Be(asociado);
    }

    [HumansFact]
    public async Task OpenAgendaAsync_TwoItems_MailsEachRecipientOnceWithCandidates()
    {
        var (asociado, _) = StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Budget", 1);
        var label = (string key) => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = key };
        await _fx.Service.CreateDraftAsync(
            RankedDraft(assemblyId, 2) with { Options = [new("ana", 0, label("ana")), new("ben", 1, label("ben"))] },
            _actorId);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);

        await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: false, _actorId);

        var message = SentMessages().Should()
            .ContainSingle(m => m.TemplateName == "general_assembly_voting_opened").Subject;
        message.UserId.Should().Be(asociado);
        message.TemplateName.Should().Be("general_assembly_voting_opened");
        message.HtmlBody.Should().Contain("Budget").And.Contain("Treasurer").And.Contain("Candidates: ana, ben");
    }

    [HumansFact]
    public async Task OpenAgendaAsync_BoardOnly_MailsBoardMembersOnly()
    {
        var (assemblyId, boardMember, _) = await AnnounceWithBoardMemberAsync();

        await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: true, _actorId);

        SentMessages().Where(m => string.Equals(m.TemplateName, "general_assembly_voting_opened", StringComparison.Ordinal))
            .Select(m => m.UserId).Should().Equal(boardMember);
    }

    [HumansFact]
    public async Task MailAgendaOpenedAsync_AfterBoardOnly_MailsTheRest()
    {
        var (assemblyId, _, asociado) = await AnnounceWithBoardMemberAsync();
        await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: true, _actorId);

        var (result, _) = await _fx.Service.MailAgendaOpenedAsync(assemblyId, _actorId);

        result.Should().Be(AssemblyVoteActionResult.Ok);
        SentMessages().Where(m => string.Equals(m.TemplateName, "general_assembly_voting_opened", StringComparison.Ordinal))
            .Select(m => m.UserId).Should().Contain(asociado);
    }

    [HumansFact]
    public async Task MailAgendaOpenedAsync_NothingOpen_MailsNobody()
    {
        var (assemblyId, _, _) = await AnnounceWithBoardMemberAsync();

        var (result, _) = await _fx.Service.MailAgendaOpenedAsync(assemblyId, _actorId);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
        SentMessages().Should().NotContain(m => string.Equals(m.TemplateName, "general_assembly_voting_opened", StringComparison.Ordinal));
    }

    [HumansFact]
    public async Task UpdateAssemblyAsync_NewStartAfterVotingOpened_ReturnsWrongState()
    {
        var (assemblyId, _) = await OpenTwoItemsAsync();

        var result = await _fx.Service.UpdateAssemblyAsync(assemblyId,
            new GeneralAssemblyDraft(AssemblyStart + Duration.FromHours(1), "Online", new Dictionary<string, string>(StringComparer.Ordinal)),
            _actorId);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task UpdateAssemblyAsync_NewPlaceAfterVotingOpened_Saves()
    {
        var (assemblyId, _) = await OpenTwoItemsAsync();

        var result = await _fx.Service.UpdateAssemblyAsync(assemblyId,
            new GeneralAssemblyDraft(AssemblyStart, "https://meet.example/new", new Dictionary<string, string>(StringComparer.Ordinal)),
            _actorId);

        result.Should().Be(AssemblyVoteActionResult.Ok);
    }

    [HumansFact]
    public async Task CreateDraftAsync_AssemblyVotingOpened_ReturnsWrongState()
    {
        var (assemblyId, _) = await OpenTwoItemsAsync();
        var text = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "Late item" };

        var (id, result) = await _fx.Service.CreateDraftAsync(
            new AssemblyVoteDraft(
                text, text, "en", null, AssemblyVoteKind.YesNo, RequiredMajority.Simple,
                IndicativeAudience.None, BallotDisclosure.BoardOnly, null,
                _fx.Clock.GetCurrentInstant() + Duration.FromDays(16), [], assemblyId, 3),
            _actorId);

        id.Should().BeNull();
        result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task AnnounceAsync_AfterVotingOpened_ReturnsWrongState()
    {
        var (assemblyId, _) = await OpenTwoItemsAsync();

        var (result, recipients) = await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
        recipients.Should().Be(0);
    }

    [HumansFact]
    public async Task GetAssembliesAsync_VotesOnSeveralItems_CountsEachPersonOnce()
    {
        var (assemblyId, items) = await OpenTwoItemsAsync();
        var both = Guid.NewGuid();
        var one = Guid.NewGuid();
        foreach (var item in items)
        {
            var row = await _fx.AddRosterRowAsync(item, both, isOfficial: true);
            await _fx.AddBallotAsync(item, row.Id, AssemblyBallotChoice.Yes);
        }
        var oneRow = await _fx.AddRosterRowAsync(items[0], one, isOfficial: true);
        await _fx.AddBallotAsync(items[0], oneRow.Id, AssemblyBallotChoice.No);

        var listed = (await _fx.Service.GetAssembliesAsync()).Single(a => a.Id == assemblyId);

        listed.Voters.Should().Be(2);
        listed.VotingOpenedAt.Should().Be(_fx.Clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task GetAssembliesAsync_IndicativeBallot_LeftOutOfTurnout()
    {
        var (assemblyId, items) = await OpenTwoItemsAsync();
        var official = await _fx.AddRosterRowAsync(items[1], Guid.NewGuid(), isOfficial: true);
        await _fx.AddBallotAsync(items[1], official.Id, AssemblyBallotChoice.Yes);
        var indicative = await _fx.AddRosterRowAsync(items[0], Guid.NewGuid(), isOfficial: false);
        await _fx.AddBallotAsync(items[0], indicative.Id, AssemblyBallotChoice.Yes);

        var listed = (await _fx.Service.GetAssembliesAsync()).Single(a => a.Id == assemblyId);

        // The opened roster holds the stubbed Asociado, who has not voted.
        listed.Voters.Should().Be(1);
        listed.Electorate.Should().Be(2);
    }

    [HumansFact]
    public async Task ShredBallotsAsync_Day40_ReturnsWrongState()
    {
        var (secretary, vocales) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);
        _fx.Clock.Advance(Duration.FromDays(40));

        var (result, shredded) = await _fx.Service.ShredBallotsAsync(_startedAssembly);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
        shredded.Should().Be(0);
        (await _fx.Db.AssemblyBallots.AsNoTracking().ToListAsync()).Should().OnlyContain(b => b.Choice != null);
    }

    [HumansFact]
    public async Task ShredBallotsAsync_ItemStillOpen_ReturnsWrongState()
    {
        var (secretary, _) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);

        (await _fx.Service.GetBallotShredAsync(_startedAssembly))!.UnlocksAt.Should().BeNull();
        (await _fx.Service.ShredBallotsAsync(_startedAssembly)).Result.Should().Be(AssemblyVoteActionResult.WrongState);
    }

    [HumansFact]
    public async Task ShredBallotsAsync_Day41_EmptiesChoicesKeepsRows()
    {
        var (secretary, vocales) = await StartElectionsAsync();
        await _fx.Service.StopAsync(secretary, _actorId);
        await _fx.Service.StopAsync(vocales, _actorId);
        var votersBefore = (await _fx.Service.GetAssembliesAsync()).Single(a => a.Id == _startedAssembly).Voters;
        _fx.Clock.Advance(Duration.FromDays(41));

        (await _fx.Service.GetBallotShredAsync(_startedAssembly))!.Unlocked.Should().BeTrue();
        var (result, shredded) = await _fx.Service.ShredBallotsAsync(_startedAssembly);

        result.Should().Be(AssemblyVoteActionResult.Ok);
        shredded.Should().Be(6);
        (await _fx.Db.AssemblyBallots.AsNoTracking().ToListAsync())
            .Should().HaveCount(6).And.OnlyContain(b => b.Choice == null && b.Ranking == null);
        (await _fx.Service.GetAssembliesAsync()).Single(a => a.Id == _startedAssembly).Voters.Should().Be(votersBefore);
        (await _fx.Service.GetAssemblyResultsAsync(_startedAssembly, viewerIsBoardOrAdmin: true))!
            .Results.Should().HaveCount(2);
        await _fx.Audit.Received(2).LogAsync(
            GovernanceAuditActions.AssemblyBallotsShredded, Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>());
    }

    private async Task<(Guid AssemblyId, Guid[] Items)> OpenTwoItemsAsync()
    {
        StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();
        Guid[] items = [await AddItemAsync(assemblyId, "Budget", 1), await AddItemAsync(assemblyId, "Statutes", 2)];
        var (result, _, _, _) = await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: false, _actorId);
        result.Should().Be(AssemblyVoteActionResult.Ok);
        return (assemblyId, items);
    }

    private async Task<(Guid AssemblyId, Guid BoardMember, Guid Asociado)> AnnounceWithBoardMemberAsync()
    {
        var (asociado, colaborador) = StubTwoTiers();
        var boardMember = Guid.NewGuid();
        _fx.StubActiveUsers(asociado, colaborador, boardMember);
        _fx.SystemRoles.GetActiveUserIdsInRoleAsync(RoleNames.Board, Arg.Any<CancellationToken>()).Returns([boardMember]);
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Budget", 1);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId);
        return (assemblyId, boardMember, asociado);
    }

    [HumansFact]
    public async Task StopAgendaAsync_OpenItems_StopsOnlyThatAssembly()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        var other = await AddElectionAsync(await CreateAssemblyAsync(), "Treasurer", 1, 1, AssemblyVoteStatus.Open);

        var (_, stopped) = await _fx.Service.StopAgendaAsync(assemblyId, _actorId);

        stopped.Should().Be(2);
        (await StatusOfAsync(secretary)).Should().Be(AssemblyVoteStatus.Closed);
        (await StatusOfAsync(vocales)).Should().Be(AssemblyVoteStatus.Closed);
        (await StatusOfAsync(other)).Should().Be(AssemblyVoteStatus.Open);
    }

    [HumansFact]
    public async Task RunSweepAsync_AgendaItemClosingSoon_SendsNoReminder()
    {
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);
        var assemblyId = await CreateAssemblyAsync();
        var vote = await _fx.AddVoteAsync(closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromHours(12));
        await _fx.AddRosterRowAsync(vote.Id, member, isOfficial: true);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id);
        stored.GeneralAssemblyId = assemblyId;
        await _fx.Db.SaveChangesAsync();
        _fx.Db.ChangeTracker.Clear();

        await _fx.Service.RunSweepAsync();

        SentMessages().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RunSweepAsync_AssemblyStartsWithinDay_RemindsNonVotersOnce()
    {
        var (voted, partly, none) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _fx.StubActiveUsers(voted, partly, none);
        var assemblyId = await CreateAssemblyAsync(_fx.Clock.GetCurrentInstant() + Duration.FromHours(20));
        var budget = await AddOpenItemAsync(assemblyId, "Budget", 1);
        var statutes = await AddOpenItemAsync(assemblyId, "Statutes", 2);
        foreach (var member in new[] { voted, partly, none })
        {
            var budgetRow = await _fx.AddRosterRowAsync(budget, member, isOfficial: true);
            var statutesRow = await _fx.AddRosterRowAsync(statutes, member, isOfficial: true);
            if (member != none) await _fx.AddBallotAsync(budget, budgetRow.Id, AssemblyBallotChoice.Yes);
            if (member == voted) await _fx.AddBallotAsync(statutes, statutesRow.Id, AssemblyBallotChoice.Yes);
        }

        await _fx.Service.RunSweepAsync();
        await _fx.Service.RunSweepAsync();

        var reminders = SentMessages()
            .Where(m => string.Equals(m.TemplateName, "general_assembly_vote_reminder", StringComparison.Ordinal)).ToList();
        reminders.Select(m => m.UserId).Should().BeEquivalentTo([partly, none]);
        var partlyBody = reminders.Single(m => m.UserId == partly).HtmlBody;
        partlyBody.Should().Contain("Statutes").And.NotContain("Budget").And.Contain($"/Governance/Assembly/{assemblyId}/Vote");
    }

    [HumansFact]
    public async Task RunSweepAsync_AssemblyStarted_SendsNoReminder()
    {
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);
        var assemblyId = await CreateAssemblyAsync(_fx.Clock.GetCurrentInstant() + Duration.FromHours(1));
        var item = await AddOpenItemAsync(assemblyId, "Budget", 1);
        await _fx.AddRosterRowAsync(item, member, isOfficial: true);
        _fx.Clock.Advance(Duration.FromHours(2));

        await _fx.Service.RunSweepAsync();

        SentMessages().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RunSweepAsync_BoardOnlyOpening_RemindsOnlyBoard()
    {
        var (assemblyId, boardMember, _) = await AnnounceWithBoardMemberAsync();
        await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: true, _actorId);
        _fx.Clock.Advance(Duration.FromDays(15) - Duration.FromHours(20));

        await _fx.Service.RunSweepAsync();

        AssemblyReminders().Should().Equal(boardMember);
    }

    [HumansFact]
    public async Task RunSweepAsync_EveryoneMailed_RemindsMembers()
    {
        var (assemblyId, _, asociado) = await AnnounceWithBoardMemberAsync();
        await _fx.Service.OpenAgendaAsync(assemblyId, mailBoardOnly: true, _actorId);
        await _fx.Service.MailAgendaOpenedAsync(assemblyId, _actorId);
        _fx.Clock.Advance(Duration.FromDays(15) - Duration.FromHours(20));

        await _fx.Service.RunSweepAsync();

        AssemblyReminders().Should().Contain(asociado);
    }

    private List<Guid?> AssemblyReminders() =>
        [.. SentMessages()
            .Where(m => string.Equals(m.TemplateName, "general_assembly_vote_reminder", StringComparison.Ordinal))
            .Select(m => m.UserId)];

    private async Task<Guid> AddOpenItemAsync(Guid assemblyId, string title, int agendaOrder)
    {
        var vote = await _fx.AddVoteAsync(closesAt: _fx.Clock.GetCurrentInstant() + Duration.FromDays(8));
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id);
        stored.Title = new GovernanceLocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = title });
        stored.GeneralAssemblyId = assemblyId;
        stored.AgendaOrder = agendaOrder;
        await _fx.Db.SaveChangesAsync();
        _fx.Db.ChangeTracker.Clear();
        return vote.Id;
    }

    [HumansFact]
    public async Task FindDraftProblemAsync_ElectionEmptyText_Accepts()
    {
        var draft = RankedDraft(await CreateAssemblyAsync(), 1) with
        {
            OfficialText = new Dictionary<string, string>(StringComparer.Ordinal),
        };

        (await _fx.Service.FindDraftProblemAsync(draft)).Should().BeNull();
    }

    [HumansFact]
    public async Task FindDraftProblemAsync_ElectionOneCandidate_Accepts()
    {
        var label = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "Ana" };
        var draft = RankedDraft(await CreateAssemblyAsync(), 1) with { Options = [new("ana", 0, label)] };

        (await _fx.Service.FindDraftProblemAsync(draft)).Should().BeNull();
    }

    private Guid _startedAssembly;

    /// <summary>An assembly that has just started with two open elections: Secretary, then two Vocales.</summary>
    private async Task<(Guid Secretary, Guid Vocales)> StartElectionsAsync()
    {
        _startedAssembly = await CreateAssemblyAsync(_fx.Clock.GetCurrentInstant() + Duration.FromHours(1));
        var secretary = await AddElectionAsync(_startedAssembly, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(_startedAssembly, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        _fx.Clock.Advance(Duration.FromHours(2));
        return (secretary, vocales);
    }

    private async Task<AssemblyVoteStatus> StatusOfAsync(Guid voteId) =>
        (await _fx.Db.AssemblyVotes.AsNoTracking().SingleAsync(v => v.Id == voteId)).Status;

    private Instant AssemblyStart => _fx.Clock.GetCurrentInstant() + Duration.FromDays(15);

    private static readonly string[][] CarlaFirst = [["carla", "ben", "ana"], ["carla", "ben", "ana"]];

    private AssemblyVoteDraft RankedDraft(Guid assemblyId, int agendaOrder)
    {
        var text = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "Treasurer" };
        return new AssemblyVoteDraft(
            text, text, "en", null, AssemblyVoteKind.RankedChoice, RequiredMajority.Simple,
            IndicativeAudience.None, BallotDisclosure.BoardOnly, null,
            _fx.Clock.GetCurrentInstant() + Duration.FromDays(16), [], assemblyId, agendaOrder);
    }

    /// <summary>
    /// A ranked item standing ana, ben, carla. Official ballots default to ana, ben, carla twice
    /// and ben, carla, ana once; indicative ballots, when given, add an indicative audience.
    /// </summary>
    private async Task<Guid> AddElectionAsync(
        Guid assemblyId, string title, int? agendaOrder, int seats, AssemblyVoteStatus status,
        string[][]? official = null, string[][]? indicative = null)
    {
        var vote = await _fx.AddVoteAsync(
            status, AssemblyVoteKind.RankedChoice,
            indicativeAudience: indicative is null ? IndicativeAudience.None : IndicativeAudience.Colaboradores,
            options: [("ana", 0), ("ben", 1), ("carla", 2)]);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id);
        stored.Title = new GovernanceLocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = title });
        stored.GeneralAssemblyId = assemblyId;
        stored.AgendaOrder = agendaOrder;
        stored.Seats = seats;
        await _fx.Db.SaveChangesAsync();
        _fx.Db.ChangeTracker.Clear();

        foreach (var ranking in official ?? [["ana", "ben", "carla"], ["ana", "ben", "carla"], ["ben", "carla", "ana"]])
        {
            var row = await _fx.AddRosterRowAsync(vote.Id, Guid.NewGuid(), isOfficial: true);
            await _fx.AddBallotAsync(vote.Id, row.Id, AssemblyBallotChoice.Ranked, ranking);
        }

        foreach (var ranking in indicative ?? [])
        {
            var row = await _fx.AddRosterRowAsync(vote.Id, Guid.NewGuid(), isOfficial: false);
            await _fx.AddBallotAsync(vote.Id, row.Id, AssemblyBallotChoice.Ranked, ranking);
        }

        return vote.Id;
    }

    private async Task LinkAsync(Guid voteId, string key, Guid userId)
    {
        var option = await _fx.Db.AssemblyVoteOptions.SingleAsync(o => o.VoteId == voteId && o.Key == key);
        option.UserId = userId;
        await _fx.Db.SaveChangesAsync();
        _fx.Db.ChangeTracker.Clear();
    }

    private async Task<Guid> CreateAssemblyAsync(Instant? startsAt = null) =>
        (await _fx.Service.CreateAssemblyAsync(
            new GeneralAssemblyDraft(
                startsAt ?? AssemblyStart,
                "Online",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Join at 18:00." }),
            _actorId))!.Value;

    private async Task<Guid> AddItemAsync(Guid assemblyId, string title, int agendaOrder)
    {
        var text = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = title };
        var (id, _) = await _fx.Service.CreateDraftAsync(
            new AssemblyVoteDraft(
                text, text, "en", null, AssemblyVoteKind.YesNo, RequiredMajority.Simple,
                IndicativeAudience.None, BallotDisclosure.BoardOnly, null,
                _fx.Clock.GetCurrentInstant() + Duration.FromDays(16), [], assemblyId, agendaOrder),
            _actorId);
        id.Should().NotBeNull();
        return id.Value;
    }

    private (Guid Asociado, Guid Colaborador) StubTwoTiers()
    {
        var asociado = Guid.NewGuid();
        var colaborador = Guid.NewGuid();
        _fx.StubActiveUsers(asociado, colaborador);
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(MembershipTier.Asociado, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([asociado]));
        _fx.Applications.GetActiveApprovedTierUserIdsAsync(MembershipTier.Colaborador, Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Guid>>([colaborador]));
        return (asociado, colaborador);
    }

    private List<EmailMessage> SentMessages() =>
        [.. _fx.Email.ReceivedCalls().Select(c => c.GetArguments()[0]).OfType<EmailMessage>()];
}
