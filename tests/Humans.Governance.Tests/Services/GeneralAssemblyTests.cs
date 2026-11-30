using AwesomeAssertions;
using Humans.Email.Contracts;
using Humans.Governance.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;
using Humans.Governance.Tests.Infrastructure;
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
