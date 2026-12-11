using AwesomeAssertions;
using Humans.Shifts.Contracts;
using Humans.MailerLite.Tests.Infrastructure;
using Humans.MailerLite.Services.Audiences;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.MailerLite.Tests.Audiences;

public class ShiftViewAudienceTests
{
    private const int EventEndOffset = 5;

    [HumansFact]
    public async Task SetupAudience_ReturnsOnlyUsersWithActiveBuildPeriodShift()
    {
        var build = Guid.NewGuid();   // DayOffset -3, Confirmed → IN
        var @event = Guid.NewGuid();  // DayOffset  2, Confirmed → OUT
        var strike = Guid.NewGuid();  // DayOffset  8, Confirmed → OUT
        var bailed = Guid.NewGuid();  // DayOffset -3, Bailed    → OUT
        var none = Guid.NewGuid();    // no signups              → OUT

        var views = new Dictionary<Guid, ShiftUserSummary>
        {
            [build] = ViewWith(-3, SignupStatus.Confirmed),
            [@event] = ViewWith(2, SignupStatus.Confirmed),
            [strike] = ViewWith(8, SignupStatus.Confirmed),
            [bailed] = ViewWith(-3, SignupStatus.Bailed),
            [none] = ShiftUserSummary.Empty(),
        };

        var members = await NewAudience(views, ShiftPeriod.Build)
            .ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([build]);
    }

    [HumansFact]
    public async Task EventAudience_ReturnsOnlyUsersWithActiveEventPeriodShift()
    {
        var build = Guid.NewGuid();
        var @event = Guid.NewGuid();
        var strike = Guid.NewGuid();

        var views = new Dictionary<Guid, ShiftUserSummary>
        {
            [build] = ViewWith(-3, SignupStatus.Pending),
            [@event] = ViewWith(2, SignupStatus.Pending),
            [strike] = ViewWith(8, SignupStatus.Pending),
        };

        var members = await NewAudience(views, ShiftPeriod.Event)
            .ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([@event]);
    }

    [HumansFact]
    public async Task StrikeAudience_ReturnsOnlyUsersWithActiveStrikePeriodShift()
    {
        var build = Guid.NewGuid();
        var @event = Guid.NewGuid();
        var strike = Guid.NewGuid();

        var views = new Dictionary<Guid, ShiftUserSummary>
        {
            [build] = ViewWith(-3, SignupStatus.Confirmed),
            [@event] = ViewWith(5, SignupStatus.Confirmed),
            [strike] = ViewWith(8, SignupStatus.Confirmed),
        };

        var members = await NewAudience(views, ShiftPeriod.Strike)
            .ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([strike]);
    }

    [HumansFact]
    public void Metadata_Keys_MatchExpected()
    {
        IReadOnlyDictionary<Guid, ShiftUserSummary> empty = new Dictionary<Guid, ShiftUserSummary>();

        var setup = NewAudience(empty, ShiftPeriod.Build);
        setup.Key.Should().Be("has-shift-setup");
        setup.MailerLiteGroupName.Should().Be("Humans - Has Shift - Setup");

        var @event = NewAudience(empty, ShiftPeriod.Event);
        @event.Key.Should().Be("has-shift-event");
        @event.MailerLiteGroupName.Should().Be("Humans - Has Shift - Event");

        var strike = NewAudience(empty, ShiftPeriod.Strike);
        strike.Key.Should().Be("has-shift-strike");
        strike.MailerLiteGroupName.Should().Be("Humans - Has Shift - Strike");
    }

    private static HasShiftAudience NewAudience(
        IReadOnlyDictionary<Guid, ShiftUserSummary> viewsByUser, ShiftPeriod period)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        users.GetAllUserInfosAsync(Arg.Any<CancellationToken>())
            .Returns(viewsByUser.Keys
                .Select(id => UserInfoFixtures.FromUser(new User { Id = id }))
                .ToList());

        var shiftView = Substitute.For<IShiftView>();
        shiftView.GetUsersAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, ShiftUserSummary>>(viewsByUser));

        return new HasShiftAudience(shiftView, users, MarketingPreferenceStubs.For(), period);
    }

    /// <summary>
    /// One signup in the period <paramref name="dayOffset"/> falls in — the
    /// section resolves the period against the event's offsets before the
    /// summary crosses the boundary, so the test states it directly.
    /// </summary>
    private static ShiftUserSummary ViewWith(int dayOffset, SignupStatus status)
    {
        var period =
            dayOffset < 0 ? ShiftPeriod.Build :
            dayOffset <= EventEndOffset ? ShiftPeriod.Event :
            ShiftPeriod.Strike;
        return ShiftFixtures.UserSummary(
            [ShiftFixtures.Signup(status: status, period: period)]);
    }
}
