using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Enums;
using Humans.Notifications.Contracts;
using Humans.Permissions.Contracts;
using Humans.Shifts.Contracts;
using Humans.Shifts.Data;
using Humans.Shifts.Domain;
using Humans.Shifts.Services;
using Humans.Shifts.Tests.Infrastructure;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;

namespace Humans.Shifts.Tests.Services;

public sealed class ShiftWeeklyDigestTests : ShiftsTestHarness
{
    private static readonly Instant TestNow = Instant.FromUtc(2026, 6, 15, 7, 0);

    private readonly INotificationEmitter _notifier = Substitute.For<INotificationEmitter>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly Guid _coordinatorId = Guid.NewGuid();
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly ShiftWeeklyDigestJob _job;
    private EventSettings _event = null!;

    public ShiftWeeklyDigestTests()
        : base(TestNow)
    {
        var services = new ServiceLocatorBuilder().With(_teams).With(_roles).Build();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()) with { PreferredLanguage = "en" });
        _roles.GetActiveUserIdsInRoleAsync(ShiftsRoles.ShiftsAdmin, Arg.Any<CancellationToken>()).Returns([_adminId]);

        _job = new ShiftWeeklyDigestJob(new ShiftSignupService(
            new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock),
            Substitute.For<IVolunteerTrackingRepository>(),
            NewCalendarResolver(),
            AuditLog,
            _notifier,
            services,
            Clock,
            NullLogger<ShiftSignupService>.Instance,
            users,
            TestShiftsCaller.Create(Caller, Substitute.For<IPermissionLookup>(), () => CallerHoldsAll),
            Substitute.For<IPermissionLookup>(),
            Substitute.For<IStringLocalizer<ShiftsResource>>().AddFormatting()));
    }

    [HumansFact]
    public async Task ExecuteAsync_DepartmentWithNews_NotifiesItsCoordinators()
    {
        await SeedBusyWeekAsync();

        await _job.ExecuteAsync(Xunit.TestContext.Current.CancellationToken);

        var department = SendTo(_coordinatorId);
        department[0].Should().Be(ShiftsNotificationSources.ShiftWeeklyDigest);
        department[3].Should().Be("Weekly shifts summary: Gate");
        ((string)department[5]!).Should().Be(
            "New signups: 1\nBails: 1\nWaiting for approval: 1, the oldest since Fri Jun 5\nShifts in the coming week below their minimum: 1");
        department[6].Should().Be("/Teams/gate/Shifts");
    }

    [HumansFact]
    public async Task ExecuteAsync_DepartmentWithNews_SendsShiftsAdminsRollup()
    {
        await SeedBusyWeekAsync();

        await _job.ExecuteAsync(Xunit.TestContext.Current.CancellationToken);

        var rollup = SendTo(_adminId);
        rollup[3].Should().Be("Weekly shifts summary for Elsewhere 2026");
        rollup[5].Should().Be("Gate: new 1 · bails 1 · waiting 1 · below minimum 1");
        rollup[6].Should().Be("/Shifts/Dashboard");
    }

    [HumansFact]
    public async Task ExecuteAsync_DepartmentWithNews_AuditsEachSend()
    {
        await SeedBusyWeekAsync();

        await _job.ExecuteAsync(Xunit.TestContext.Current.CancellationToken);

        await AuditLog.Received(2).LogAsync(ShiftsAuditActions.ShiftWeeklyDigestSent, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), nameof(ShiftWeeklyDigestJob), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task ExecuteAsync_NoShiftsAdmins_AuditsOnlyDepartmentSend()
    {
        _roles.GetActiveUserIdsInRoleAsync(ShiftsRoles.ShiftsAdmin, Arg.Any<CancellationToken>()).Returns([]);
        await SeedBusyWeekAsync();

        await _job.ExecuteAsync(Xunit.TestContext.Current.CancellationToken);

        await AuditLog.Received(1).LogAsync(ShiftsAuditActions.ShiftWeeklyDigestSent, Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), nameof(ShiftWeeklyDigestJob), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task ExecuteAsync_QuietWeek_SendsNothing()
    {
        var shift = SeedShift(dayOffset: 5, minVolunteers: 1);
        AddSignup(shift, SignupStatus.Confirmed, created: TestNow - Duration.FromDays(30));
        await SaveAllAsync();

        await _job.ExecuteAsync(Xunit.TestContext.Current.CancellationToken);

        _notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task ExecuteAsync_NoShiftStillToCome_SendsNothing()
    {
        var shift = SeedShift(dayOffset: -20, minVolunteers: 2);
        AddSignup(shift, SignupStatus.Pending, created: TestNow - Duration.FromDays(1));
        await SaveAllAsync();

        await _job.ExecuteAsync(Xunit.TestContext.Current.CancellationToken);

        _notifier.ReceivedCalls().Should().BeEmpty();
    }

    private async Task SeedBusyWeekAsync()
    {
        var shift = SeedShift(dayOffset: -13, minVolunteers: 2);
        AddSignup(shift, SignupStatus.Pending, created: TestNow - Duration.FromDays(10));
        AddSignup(shift, SignupStatus.Confirmed, created: TestNow - Duration.FromDays(2));
        AddSignup(shift, SignupStatus.Bailed, created: TestNow - Duration.FromDays(20), reviewed: TestNow - Duration.FromDays(1));
        await SaveAllAsync();
    }

    private object?[] SendTo(Guid recipientId) =>
        _notifier.ReceivedCalls().Select(call => call.GetArguments())
            .Single(args => ((IReadOnlyList<Guid>)args[4]!).Contains(recipientId));

    private Shift SeedShift(int dayOffset, int minVolunteers)
    {
        _event = new EventSettings { Id = Guid.NewGuid(), CreatedAt = TestNow, UpdatedAt = TestNow };
        Calendars[_event.Id] = new TestEventCalendar
        {
            Id = _event.Id,
            EventName = "Elsewhere 2026",
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = new LocalDate(2026, 7, 1),
            BuildStartOffset = -21,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
            IsActive = true,
        };
        ShiftsDb.EventSettings.Add(_event);
        var teamId = Guid.NewGuid();
        _teams.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(new TeamInfo(
            teamId, "Gate", null, "gate",
            IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
            RequiresApproval: false, IsPublicPage: false, IsHidden: false,
            IsPromotedToDirectory: false, CreatedAt: Instant.MinValue,
            Members: [new(Guid.NewGuid(), _coordinatorId, string.Empty, null, TeamMemberRole.Coordinator, Instant.MinValue)]));
        var rota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = _event.Id,
            TeamId = teamId,
            Name = "Gate Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.RequireApproval,
            Period = RotaPeriod.Build,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            EventSettings = _event,
        };
        ShiftsDb.Rotas.Add(rota);
        var shift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            DayOffset = dayOffset,
            StartTime = new LocalTime(10, 0),
            Duration = Duration.FromHours(4),
            MinVolunteers = minVolunteers,
            MaxVolunteers = 5,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            Rota = rota,
        };
        ShiftsDb.Shifts.Add(shift);
        return shift;
    }

    private void AddSignup(Shift shift, SignupStatus status, Instant created, Instant? reviewed = null) =>
        ShiftsDb.ShiftSignups.Add(new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            UserId = Guid.NewGuid(),
            Status = status,
            ReviewedAt = reviewed,
            CreatedAt = created,
            UpdatedAt = created,
        });
}
