using Humans.Auth.Contracts;
using AwesomeAssertions;
using Humans.Base;
using Humans.Camps.Contracts;
using Humans.Teams.Contracts;
using Humans.Tickets.Services;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;
using Humans.Tickets.Contracts;

namespace Humans.Tickets.Tests.Services;

public class OnsiteRosterServiceTests
{
    private readonly ITicketService _users = Substitute.For<ITicketService>();
    private readonly ICampService _camps = Substitute.For<ICampService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IStringLocalizer<SharedResource> _sharedLocalizer =
        Substitute.For<IStringLocalizer<SharedResource>>();

    private OnsiteRosterService NewService() =>
        new(_users, _camps, _teams, _roles, _sharedLocalizer);

    private static readonly Guid EventId = Guid.NewGuid();

    public OnsiteRosterServiceTests()
    {
        _camps.GetVisibleCampingAsync(EventId, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, CampingInfo>());
    }

    private static EventParticipationInfo Onsite(Guid userId, Instant? checkedInAt, Guid? eventId = null) =>
        new(userId, eventId ?? EventId, 2026, ParticipationStatus.Attended, ParticipationSource.TicketSync, null, checkedInAt);

    [HumansFact]
    public async Task GetRosterAsync_OtherEventsArrivals_AreLeftOut()
    {
        _users.GetAllParticipationsAsync(Arg.Any<CancellationToken>())
            .Returns([Onsite(Guid.NewGuid(), Instant.FromUtc(2026, 7, 8, 12, 0), eventId: Guid.NewGuid())]);

        var result = await NewService().GetRosterAsync(EventId, null, null, null);

        result.Rows.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetRosterAsync_EmptyOnsite_ReturnsEmpty()
    {
        _users.GetAllParticipationsAsync(Arg.Any<CancellationToken>())
            .Returns(new List<EventParticipationInfo>());

        var service = NewService();
        var result = await service.GetRosterAsync(EventId, null, null, null);

        result.Rows.Should().BeEmpty();
        await _camps.DidNotReceive().GetVisibleCampingAsync(Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetRosterAsync_NoFilters_ReturnsAllOnsite()
    {
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var ts = Instant.FromUtc(2026, 7, 8, 12, 0);

        _users.GetAllParticipationsAsync(Arg.Any<CancellationToken>())
            .Returns(new List<EventParticipationInfo>
            {
                Onsite(aliceId, ts),
                Onsite(bobId, ts),
            });

        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
        _roles.GetActiveForUserAsync(aliceId, Arg.Any<CancellationToken>())
            .Returns(new List<SystemRoleSnapshot> { new("Board", ValidTo: null) });
        _roles.GetActiveForUserAsync(bobId, Arg.Any<CancellationToken>())
            .Returns(new List<SystemRoleSnapshot>());

        var service = NewService();
        var result = await service.GetRosterAsync(EventId, null, null, null);

        result.Rows.Should().HaveCount(2);
        result.Rows.Single(r => r.UserId == aliceId).RoleNames.Should().Contain("Board");
        result.AvailableRoles.Should().Contain("Board");
    }

    [HumansFact]
    public async Task GetRosterAsync_RoleFilter_NarrowsToHolders()
    {
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var ts = Instant.FromUtc(2026, 7, 8, 12, 0);

        _users.GetAllParticipationsAsync(Arg.Any<CancellationToken>())
            .Returns(new List<EventParticipationInfo>
            {
                Onsite(aliceId, ts),
                Onsite(bobId, ts),
            });

        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
        _roles.GetActiveForUserAsync(aliceId, Arg.Any<CancellationToken>())
            .Returns(new List<SystemRoleSnapshot> { new("Board", ValidTo: null) });
        _roles.GetActiveForUserAsync(bobId, Arg.Any<CancellationToken>())
            .Returns(new List<SystemRoleSnapshot>());

        var service = NewService();
        var result = await service.GetRosterAsync(EventId, null, null, "Board");

        result.Rows.Should().ContainSingle();
        result.Rows[0].UserId.Should().Be(aliceId);
    }

    [HumansFact]
    public async Task GetRosterAsync_SkipsRowsWithNullCheckedInAt()
    {
        // An Attended row can lack a stored check-in timestamp. The service filters
        // these out — they don't belong in a "currently onsite" view.
        var nullId = Guid.NewGuid();
        var liveId = Guid.NewGuid();
        var ts = Instant.FromUtc(2026, 7, 8, 12, 0);

        _users.GetAllParticipationsAsync(Arg.Any<CancellationToken>())
            .Returns(new List<EventParticipationInfo>
            {
                Onsite(nullId, null),
                Onsite(liveId, ts),
            });
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
        _roles.GetActiveForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new List<SystemRoleSnapshot>());

        var service = NewService();
        var result = await service.GetRosterAsync(EventId, null, null, null);

        result.Rows.Should().ContainSingle();
        result.Rows[0].UserId.Should().Be(liveId);
    }

    [HumansFact]
    public async Task GetRosterAsync_Camping_ShowsOnlyVisibleDeclarations()
    {
        var aliceId = Guid.NewGuid();
        var bobId = Guid.NewGuid();
        var caraId = Guid.NewGuid();
        var ts = Instant.FromUtc(2026, 7, 8, 12, 0);
        const string freeCamping = "Acampada libre";
        const string freeCampingKey = "Settings_TabFreeCamping";
        _sharedLocalizer[freeCampingKey].Returns(new LocalizedString(freeCampingKey, freeCamping));

        _users.GetAllParticipationsAsync(Arg.Any<CancellationToken>())
            .Returns([Onsite(aliceId, ts), Onsite(bobId, ts), Onsite(caraId, ts)]);

        _camps.GetVisibleCampingAsync(EventId, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, CampingInfo>
            {
                [aliceId] = new(Guid.NewGuid(), "Thunderdome 2026", []),
                [bobId] = new(null, null, []),
            });

        _teams.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());
        _roles.GetActiveForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new List<SystemRoleSnapshot>());

        var service = NewService();
        var result = await service.GetRosterAsync(EventId, null, null, null);

        var byUser = result.Rows.ToDictionary(r => r.UserId);
        byUser[aliceId].CampNames.Should().Equal("Thunderdome 2026");
        byUser[bobId].CampNames.Should().Equal(freeCamping);
        byUser[caraId].CampNames.Should().BeEmpty();
        result.AvailableCamps.Should().BeEquivalentTo(["Thunderdome 2026", freeCamping]);

        var filtered = await service.GetRosterAsync(EventId, "acampada libre", null, null);

        filtered.Rows.Should().ContainSingle().Which.UserId.Should().Be(bobId);
    }
}
