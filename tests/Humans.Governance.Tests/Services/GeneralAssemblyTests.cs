using AwesomeAssertions;
using Humans.Email.Contracts;
using Humans.Governance.Contracts;
using Humans.Governance.Domain;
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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [HumansFact]
    public async Task GetAgendaAsync_UnannouncedForMember_ReturnsNull()
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Budget", 1);

        (await _fx.Service.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: false, Ct)).Should().BeNull();
    }

    [HumansFact]
    public async Task GetAgendaAsync_Announced_ListsDraftsInAgendaOrder()
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddItemAsync(assemblyId, "Statutes", 2);
        await AddItemAsync(assemblyId, "Election", 1);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId, Ct);

        var agenda = await _fx.Service.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: false, Ct);

        agenda!.Items.Select(i => (i.Title, i.Status)).Should().Equal(
            ("Election", AssemblyVoteStatus.Draft), ("Statutes", AssemblyVoteStatus.Draft));
    }

    [HumansFact]
    public async Task AnnounceAsync_DefaultAudience_MailsOfficialRosterOnly()
    {
        var (asociado, _) = StubTwoTiers();
        var assemblyId = await CreateAssemblyAsync();

        var (result, recipients) = await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId, Ct);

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

        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId, Ct);
        await _fx.Service.AnnounceAsync(assemblyId, IndicativeAudience.None, _actorId, Ct);

        // The outbox keeps one row per delivery id, so the second press mails nobody again.
        SentMessages().Select(m => m.DeliveryId).Should().HaveCount(2).And.OnlyContain(id => id == SentMessages()[0].DeliveryId);
    }

    [HumansFact]
    public async Task OpenAsync_RankedChoiceUnderTwoOptions_ReturnsInvalid()
    {
        var vote = await _fx.AddVoteAsync(
            status: AssemblyVoteStatus.Draft, kind: AssemblyVoteKind.RankedChoice, options: [("only", 0)]);

        (await _fx.Service.OpenAsync(vote.Id, _actorId, Ct)).Should().Be(AssemblyVoteActionResult.Invalid);
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierItemOpen_NamesNoWinners()
    {
        var assemblyId = await CreateAssemblyAsync();
        await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(vocales, _actorId, Ct);

        var results = await _fx.Service.GetResultsAsync(vocales, _actorId, viewerIsBoardOrAdmin: false, Ct);

        results!.Elections!.Official.WaitingFor.Should().Be("Secretary");
        results.Elections.Official.Branches.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetResultsAsync_EarlierItemClosed_LeavesOutItsWinner()
    {
        var assemblyId = await CreateAssemblyAsync();
        var secretary = await AddElectionAsync(assemblyId, "Secretary", 1, 1, AssemblyVoteStatus.Open);
        var vocales = await AddElectionAsync(assemblyId, "Vocales", 2, 2, AssemblyVoteStatus.Open);
        await _fx.Service.StopAsync(secretary, _actorId, Ct);
        await _fx.Service.StopAsync(vocales, _actorId, Ct);

        var results = await _fx.Service.GetResultsAsync(vocales, _actorId, viewerIsBoardOrAdmin: false, Ct);

        results!.Result.Method.Should().Be(AssemblyVoteMethod.RankedPairs);
        results.Result.Official.Pairs.Should().Contain(new PairCount("ana", "ben", 2, 1));
        results.Result.Official.Support.Should().Contain(new CandidateSupport("ana", 3, 0));
        var branch = results.Elections!.Official.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Should().ContainSingle().Which.Should().BeEquivalentTo(new ChainExclusion("Secretary", ["ana"]));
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
        await _fx.Service.CancelAsync(secretary, "Postponed", _actorId, Ct);
        await _fx.Service.StopAsync(vocales, _actorId, Ct);

        var results = await _fx.Service.GetResultsAsync(vocales, _actorId, viewerIsBoardOrAdmin: false, Ct);

        var branch = results!.Elections!.Official.Branches.Should().ContainSingle().Subject;
        branch.Excluded.Should().BeEmpty();
        branch.Count.Elected.Should().Equal("ana", "ben");
    }

    [HumansFact]
    public async Task GetResultsAsync_StoredInstantRunoffResult_StillReads()
    {
        var vote = await _fx.AddVoteAsync(
            AssemblyVoteStatus.Closed, AssemblyVoteKind.RankedChoice, options: [("a", 0), ("b", 1)]);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id, Ct);
        stored.ResultJson = """
            {"Official":{"RosterSize":3,"BallotsCast":3,"YesNo":null,
            "Rounds":[{"Number":1,"Counts":{"a":2,"b":1},"Exhausted":0,"EliminatedKey":null,"WinnerKey":"a"}],
            "WinnerKey":"a","Verdict":"Passed","Notes":[]},
            "Indicative":null,"Method":"InstantRunoff","ComputedAt":"2026-09-01T10:00:00Z"}
            """;
        await _fx.Db.SaveChangesAsync(Ct);

        var results = await _fx.Service.GetResultsAsync(vote.Id, _actorId, viewerIsBoardOrAdmin: false, Ct);

        results!.Result.Official.WinnerKey.Should().Be("a");
        results.Result.Official.Pairs.Should().BeNull();
        results.Elections.Should().BeNull();
        results.ActaText.Should().Contain("Winning option: a");
    }

    /// <summary>
    /// An open ranked item standing ana, ben, carla, with three ballots: ana, ben, carla twice
    /// and ben, carla, ana once.
    /// </summary>
    private async Task<Guid> AddElectionAsync(
        Guid assemblyId, string title, int agendaOrder, int seats, AssemblyVoteStatus status)
    {
        var vote = await _fx.AddVoteAsync(
            status, AssemblyVoteKind.RankedChoice, options: [("ana", 0), ("ben", 1), ("carla", 2)]);
        var stored = await _fx.Db.AssemblyVotes.SingleAsync(v => v.Id == vote.Id, Ct);
        stored.Title = new GovernanceLocalizedText(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = title });
        stored.GeneralAssemblyId = assemblyId;
        stored.AgendaOrder = agendaOrder;
        stored.Seats = seats;
        await _fx.Db.SaveChangesAsync(Ct);
        _fx.Db.ChangeTracker.Clear();

        foreach (var ranking in new[] { new[] { "ana", "ben", "carla" }, ["ana", "ben", "carla"], ["ben", "carla", "ana"] })
        {
            var row = await _fx.AddRosterRowAsync(vote.Id, Guid.NewGuid(), isOfficial: true);
            await _fx.AddBallotAsync(vote.Id, row.Id, AssemblyBallotChoice.Ranked, ranking);
        }

        return vote.Id;
    }

    private async Task<Guid> CreateAssemblyAsync() =>
        (await _fx.Service.CreateAssemblyAsync(
            new GeneralAssemblyDraft(
                _fx.Clock.GetCurrentInstant() + Duration.FromDays(15),
                "Online",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Join at 18:00." }),
            _actorId, Ct))!.Value;

    private async Task AddItemAsync(Guid assemblyId, string title, int agendaOrder)
    {
        var text = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = title };
        var id = await _fx.Service.CreateDraftAsync(
            new AssemblyVoteDraft(
                text, text, "en", null, AssemblyVoteKind.YesNo, RequiredMajority.Simple,
                IndicativeAudience.None, BallotDisclosure.BoardOnly, null,
                _fx.Clock.GetCurrentInstant() + Duration.FromDays(16), [], assemblyId, agendaOrder),
            _actorId, Ct);
        id.Should().NotBeNull();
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
