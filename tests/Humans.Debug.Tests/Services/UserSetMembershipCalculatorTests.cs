using System.Globalization;
using Humans.Email.Contracts;
using AwesomeAssertions;
using Humans.Debug.Services;
using Humans.Settings.Contracts;
using Humans.Shifts.Contracts;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;
using NodaTime;
using NSubstitute;

namespace Humans.Debug.Tests.Services;

/// <summary>Unit tests for the Venn/UpSet set-membership mask math.</summary>
public class UserSetMembershipCalculatorTests
{
    private readonly ISettingsService _burnSettings = Substitute.For<ISettingsService>();
    private readonly IShiftView _shiftView = Substitute.For<IShiftView>();
    private readonly ITicketService _tickets = Substitute.For<ITicketService>();
    private readonly ICommunicationPreferenceService _preferences = Substitute.For<ICommunicationPreferenceService>();
    private readonly List<EventParticipationInfo> _ticketRows = [];
    private readonly Dictionary<Guid, CommunicationPreferenceSnapshot> _marketing = [];

    public UserSetMembershipCalculatorTests()
    {
        _burnSettings.GetActiveEventSettings().Returns(MakeBurnSettings(2026));
        _tickets.GetAllParticipationsAsync(Arg.Any<CancellationToken>()).Returns(_ => _ticketRows.ToList());
        _preferences.GetPreferencesForCategoryAsync(MessageCategory.Marketing, Arg.Any<CancellationToken>())
            .Returns(_ => new Dictionary<Guid, CommunicationPreferenceSnapshot>(_marketing));
    }

    [HumansFact]
    public async Task BuildAsync_EachUser_LandsInOneBucket()
    {
        // u1: profile + ticket (mask 3). u2: shift only (mask 4). u3: nothing (mask 0).
        var u1 = MakeUserInfo(hasProfile: true, ticketYear: 2026, marketingOptedOut: null);
        var u2 = MakeUserInfo(hasProfile: false, ticketYear: null, marketingOptedOut: null);
        var u3 = MakeUserInfo(hasProfile: false, ticketYear: null, marketingOptedOut: null);
        var snapshot = new List<UserInfo> { u1, u2, u3 };

        StubShifts(hasShift: [u2.Id]);

        var result = await UserSetMembershipCalculator.BuildAsync(
            snapshot, _burnSettings, _shiftView, _tickets, _preferences);

        result.TotalUsers.Should().Be(3);
        result.CountsByMask[3].Should().Be(1); // Profile | Ticket
        result.CountsByMask[4].Should().Be(1); // Shift
        result.CountsByMask[0].Should().Be(1); // none
    }

    [HumansFact]
    public async Task BuildAsync_ExplicitOptIn_SetsMarketingBit()
    {
        // Tri-state: null (no preference row) and true (opted out) must NOT set the bit;
        // only explicit false (opted in) does.
        var noPreference = MakeUserInfo(hasProfile: false, ticketYear: null, marketingOptedOut: null);
        var optedOut = MakeUserInfo(hasProfile: false, ticketYear: null, marketingOptedOut: true);
        var optedIn = MakeUserInfo(hasProfile: false, ticketYear: null, marketingOptedOut: false);
        var snapshot = new List<UserInfo> { noPreference, optedOut, optedIn };

        StubShifts(hasShift: []);

        var result = await UserSetMembershipCalculator.BuildAsync(
            snapshot, _burnSettings, _shiftView, _tickets, _preferences);

        result.MarketingOptInsCount.Should().Be(1);
    }

    [HumansFact]
    public async Task BuildAsync_Counts_SumAcrossBuckets()
    {
        var profileTicketShift = MakeUserInfo(hasProfile: true, ticketYear: 2026, marketingOptedOut: null);
        var profileOnly = MakeUserInfo(hasProfile: true, ticketYear: null, marketingOptedOut: null);
        var snapshot = new List<UserInfo> { profileTicketShift, profileOnly };

        StubShifts(hasShift: [profileTicketShift.Id]);

        var result = await UserSetMembershipCalculator.BuildAsync(
            snapshot, _burnSettings, _shiftView, _tickets, _preferences);

        result.ProfilesCount.Should().Be(2);
        result.TicketsCount.Should().Be(1);
        result.ShiftsCount.Should().Be(1);
        result.ProfileTicketShiftIntersection.Should().Be(1);
    }

    private void StubShifts(IReadOnlyCollection<Guid> hasShift) =>
        _shiftView.GetUsersAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var ids = (IEnumerable<Guid>)ci[0];
                IReadOnlyDictionary<Guid, ShiftUserSummary> dict = ids.ToDictionary(
                    id => id,
                    id => hasShift.Contains(id)
                        ? new ShiftUserSummary([], [MakeActiveSignup()])
                        : ShiftUserSummary.Empty());
                return new ValueTask<IReadOnlyDictionary<Guid, ShiftUserSummary>>(dict);
            });

    private static ShiftSignupSummary MakeActiveSignup() =>
        new(
            Id: Guid.NewGuid(),
            ShiftId: Guid.NewGuid(),
            SignupBlockId: null,
            Status: SignupStatus.Confirmed,
            RotaName: "Rota",
            RotaDescription: null,
            RotaPracticalInfo: null,
            TeamId: Guid.NewGuid(),
            EventSettingsId: Guid.NewGuid(),
            Date: new LocalDate(2026, 8, 1),
            Period: ShiftPeriod.Event,
            IsAllDay: true,
            WindowStart: LocalTime.Midnight,
            WindowEnd: LocalTime.Midnight,
            DurationHours: 8,
            ShiftDescription: null,
            AbsoluteStart: Instant.FromUtc(2026, 8, 1, 0, 0),
            AbsoluteEnd: Instant.FromUtc(2026, 8, 1, 8, 0));

    private static Guid EventIdOf(int year) => new(year, 0, 0, new byte[8]);

    private static EventSettingsInfo MakeBurnSettings(int year) =>
        new(
            Id: EventIdOf(year),
            EventName: "Elsewhere " + year.ToString(CultureInfo.InvariantCulture),
            Year: year,
            TimeZoneId: "Europe/Madrid",
            GateOpeningDate: new LocalDate(year, 7, 1),
            BuildStartOffset: -7,
            EventEndOffset: 5,
            StrikeEndOffset: 8,
            EarlyEntryCapacity: new Dictionary<int, int>(),
            BarriosEarlyEntryAllocation: null,
            EarlyEntryClose: null);

    private UserInfo MakeUserInfo(bool hasProfile, int? ticketYear, bool? marketingOptedOut)
    {
        var id = Guid.NewGuid();
        var profile = hasProfile
            ? UserFixtures.Profile()
            : null;

        if (ticketYear.HasValue)
        {
            _ticketRows.Add(new EventParticipationInfo(
                id, EventIdOf(ticketYear.Value), ticketYear.Value, ParticipationStatus.Ticketed, ParticipationSource.AdminBackfill, null, null));
        }

        if (marketingOptedOut.HasValue)
        {
            _marketing[id] = new CommunicationPreferenceSnapshot(
                MessageCategory.Marketing, marketingOptedOut.Value, InboxEnabled: true, "Test",
                Instant.FromUtc(2026, 1, 1, 0, 0));
        }

        return UserInfo.Create(
            user: new User
            {
                Id = id,
                BurnerName = hasProfile ? "Dusty" : null,
                FirstName = hasProfile ? "Dusty" : null,
                LastName = hasProfile ? "Rhoads" : null,
                PreferredLanguage = "en",
                CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            },
            userEmails: [],
            externalLogins: [],
            profile: profile);
    }
}
