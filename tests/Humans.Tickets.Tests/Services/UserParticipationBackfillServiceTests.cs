using AwesomeAssertions;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services;
using NSubstitute;

namespace Humans.Tickets.Tests.Services;

public sealed class UserParticipationBackfillServiceTests
{
    private FakeCurrentUserContext Caller { get; } = new();

    private readonly IEventParticipationManagement _users = Substitute.For<IEventParticipationManagement>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly Guid _actorId = Guid.NewGuid();
    private static readonly EventSettingsInfo Event = BurnFixtures.Burn(id: Guid.NewGuid(), eventName: "Burn 2026");
    private IReadOnlyList<(Guid UserId, ParticipationStatus Status)>? _captured;

    private UserParticipationBackfillService CreateService()
    {
        _users.BackfillParticipationsAsync(
                Event.Id,
                Arg.Do<IReadOnlyList<(Guid UserId, ParticipationStatus Status)>>(e => _captured = e),
                _actorId,
                Arg.Any<CancellationToken>())
            .Returns(ci => ((IReadOnlyList<(Guid UserId, ParticipationStatus Status)>)ci[1]).Count);

        _settings.GetEventSettingsByIdAsync(Event.Id, Arg.Any<CancellationToken>()).Returns(Event);
        return new UserParticipationBackfillService(_users, _settings, TestTicketsCaller.Create(Caller));
    }

    [HumansFact]
    public async Task Preview_ParsedRows_WritesNothing()
    {
        var userId = Guid.NewGuid();
        var result = await CreateService().As(Caller, _actorId).BackfillFromCsvAsync(Event.Id,
            $"UserId,Status\n{userId},Ticketed\ninvalid,Attended\n{userId},99\n");

        result.Succeeded.Should().BeTrue();
        result.Count.Should().Be(1);
        result.PreviewCsv.Should().Be($"UserId,Status\r\n{userId},Ticketed\r\n");
        await _users.DidNotReceiveWithAnyArgs().BackfillParticipationsAsync(Guid.Empty, null!, default, Arg.Any<CancellationToken>());

        var confirmed = await CreateService().As(Caller, _actorId).BackfillFromCsvAsync(Event.Id, result.PreviewCsv, apply: true);

        confirmed.Succeeded.Should().BeTrue();
        confirmed.Count.Should().Be(1);
        _captured.Should().Equal((userId, ParticipationStatus.Ticketed));
    }

    [HumansFact]
    public async Task SkipsHeaderAndUnparseableRows_PassesValidEntries()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var csv = $"UserId,Status\n{a},Ticketed\nnot-a-guid,Ticketed\n{b},notastatus\n{a},99\n{b},-1\n{b},NotAttending\n";

        var result = await CreateService().As(Caller, _actorId).BackfillFromCsvAsync(Event.Id, csv, apply: true);

        result.Succeeded.Should().BeTrue();
        _captured.Should().Equal((a, ParticipationStatus.Ticketed), (b, ParticipationStatus.NotAttending));
    }

    [HumansFact]
    public async Task Parse_QuotedSemicolonRows_AreParsed()
    {
        var a = Guid.NewGuid();
        var csv = $"\"{a}\";\"Ticketed\"\n";

        var result = await CreateService().As(Caller, _actorId).BackfillFromCsvAsync(Event.Id, csv, apply: true);

        result.Succeeded.Should().BeTrue();
        _captured.Should().Equal((a, ParticipationStatus.Ticketed));
    }

    [HumansTheory]
    [Xunit.InlineData(-1)]
    [Xunit.InlineData(99)]
    public async Task UndefinedNumericStatus_FailsWithoutCallingUserService(int status)
    {
        var result = await CreateService().As(Caller, _actorId).BackfillFromCsvAsync(
            Event.Id, $"{Guid.NewGuid()},{status}\n", apply: true);

        result.Succeeded.Should().BeFalse();
        await _users.DidNotReceiveWithAnyArgs().BackfillParticipationsAsync(Guid.Empty, null!, default, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task NoValidEntries_FailsWithoutCallingUserService()
    {
        var result = await CreateService().As(Caller, _actorId).BackfillFromCsvAsync(Event.Id, "garbage\nmore,garbage\n", apply: true);

        result.Succeeded.Should().BeFalse();
        await _users.DidNotReceiveWithAnyArgs().BackfillParticipationsAsync(Guid.Empty, null!, default, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UnknownEvent_FailsWithoutCallingUserService()
    {
        var result = await CreateService().As(Caller, _actorId).BackfillFromCsvAsync(
            Guid.NewGuid(), $"{Guid.NewGuid()},Ticketed\n", apply: true);

        result.Succeeded.Should().BeFalse();
        await _users.DidNotReceiveWithAnyArgs().BackfillParticipationsAsync(Guid.Empty, null!, default, Arg.Any<CancellationToken>());
    }
}
