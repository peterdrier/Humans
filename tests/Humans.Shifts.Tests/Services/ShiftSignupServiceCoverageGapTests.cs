using Humans.Permissions.Contracts;
using Humans.Base.Extensions;
using Humans.Shifts.Domain;
using Humans.Auth.Contracts;
using Humans.Teams.Domain;
using AwesomeAssertions;
using Humans.Notifications.Contracts;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Dtos;
using Humans.Shifts.Tests.Infrastructure;
using Humans.Base.Enums;
using Humans.Shifts.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Shifts.Tests.Services;

public sealed class ShiftSignupServiceCoverageGapTests : ShiftsTestHarness
{
    private static readonly Instant TestNow = Instant.FromUtc(2026, 6, 15, 12, 0);

    private readonly INotificationEmitter _notificationService;
    private readonly ITeamService _teamService;
    private readonly INotificationAutoResolve _notificationInbox = Substitute.For<INotificationAutoResolve>();
    private readonly ShiftSignupService _service;
    private readonly IUserService _users = Substitute.For<IUserService>();

    public ShiftSignupServiceCoverageGapTests()
        : base(TestNow)
    {
        _notificationService = Substitute.For<INotificationEmitter>();
        _teamService = Substitute.For<ITeamService>();
        var systemRoleService = Substitute.For<ISystemRoleService>();

        var serviceProvider = new ServiceLocatorBuilder()
            .With(_notificationInbox)
            .With(_teamService)
            .With(systemRoleService)
            .Build();

        var shiftRepo = new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock);
        var shiftMgmt = new ShiftManagementService(
            shiftRepo,
            AuditLog,
            TestShiftsCaller.Create(Caller, Substitute.For<IPermissionLookup>(), () => CallerHoldsAll),
            serviceProvider,
            NewCalendarResolver(),
            Clock,
            NullLogger<ShiftManagementService>.Instance);

        var signupRepo = new ShiftRepository(ShiftsDbFactory, ShiftsDb, Clock);
        _service = new ShiftSignupService(
            signupRepo,
            Substitute.For<IVolunteerTrackingRepository>(),
            NewCalendarResolver(),
            AuditLog,
            _notificationService,
            serviceProvider,
            Clock,
            NullLogger<ShiftSignupService>.Instance,
            _users,
            TestShiftsCaller.Create(Caller, Substitute.For<IPermissionLookup>(), () => CallerHoldsAll),
            Substitute.For<IPermissionLookup>(),
            Substitute.For<IStringLocalizer<ShiftsResource>>().AddFormatting());
    }

    [HumansTheory]
    [Xunit.MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task CoordinatorNotices_UseRecipientLanguageIncludingCalendarDate(string language)
    {
        using var actorCulture = new CultureScope("en");
        var (calendar, rota, _, userA, _) = await SeedScenarioAsync(2, 5);
        rota.Name = "Rota";
        var coordinatorId = Guid.NewGuid();
        _users.GetUserInfoAsync(coordinatorId, Arg.Any<CancellationToken>())
            .Returns(UserFixtures.MakeUserInfo(coordinatorId) with { PreferredLanguage = language });
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));
        await SaveAllAsync();
        var signup = await ShiftsDb.ShiftSignups.FirstAsync(s => s.UserId == userA);
        signup.Shift.DayOffset.Should().Be(1);

        var result = await _service.As(Caller, Guid.NewGuid()).RemoveSignupAsync(signup.Id, reason: null);

        result.Success.Should().BeTrue();
        var notices = _notificationService.ReceivedCalls().Select(call => call.GetArguments()).ToList();
        notices.Should().HaveCount(1);
        var gap = notices.Single(args => (NotificationSourceDefinition)args[0]! == ShiftsNotificationSources.ShiftCoverageGap);
        var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
        var resources = new System.Resources.ResourceManager(typeof(ShiftsResource));
        string Copy(string key, params object[] args) => string.Format(culture, resources.GetString(key, culture)!, args);
        string shiftDate;
        using (new CultureScope(language))
            shiftDate = Calendars[calendar.Id].GateOpeningDate.PlusDays(1).ToWeekdayDayMonth();
        gap[3].Should().Be(Copy("Shifts_Notification_CoverageGapTitle", "Rota", shiftDate));
        gap[5].Should().Be(Copy("Shifts_Notification_CoverageGapBody", 1, 2));
        gap[7].Should().Be(Copy("Shifts_Notification_FindCover"));
        foreach (var notice in notices)
        {
            ((IReadOnlyList<Guid>)notice[4]!).Should().ContainSingle().Which.Should().Be(coordinatorId);
            notice[6].Should().Be($"/Shifts?departmentId={rota.TeamId}");
        }
    }

    [HumansFact]
    public async Task CoordinatorNotices_DispatchFailure_OthersStillSent()
    {
        var (calendar, rota, _, userA, _) = await SeedScenarioAsync(2, 5);
        var day = Calendars[calendar.Id].GateOpeningDate.PlusDays(1);
        string DateIn(string language)
        {
            using var scope = new CultureScope(language);
            return day.ToWeekdayDayMonth();
        }
        rota.Name = "Rota";
        var unavailable = Guid.NewGuid();
        var spanish = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var team = BuildTeamInfoWithCoordinator(rota.TeamId, unavailable);
        foreach (var id in spanish)
        {
            team.Members.AddRange(BuildTeamInfoWithCoordinator(rota.TeamId, id).Members);
            _users.GetUserInfoAsync(id, Arg.Any<CancellationToken>())
                .Returns(UserFixtures.MakeUserInfo(id) with { PreferredLanguage = "es" });
        }
        _users.GetUserInfoAsync(unavailable, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(Task.FromException<UserInfo?>(new IOException("Language lookup failed"))));
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>()).Returns(team);
        _notificationService.SendAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(),
                Arg.Is<IReadOnlyList<Guid>>(ids => ids.Contains(unavailable)), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("One language dispatch failed")));
        await SaveAllAsync();
        var signup = await ShiftsDb.ShiftSignups.FirstAsync(s => s.UserId == userA);

        var result = await _service.As(Caller, Guid.NewGuid()).RemoveSignupAsync(signup.Id, reason: null);

        result.Success.Should().BeTrue();
        var notices = _notificationService.ReceivedCalls().Select(call => call.GetArguments()).ToList();
        notices.Should().HaveCount(2);
        notices.Should().OnlyContain(args => (NotificationSourceDefinition)args[0]! == ShiftsNotificationSources.ShiftCoverageGap);
        var fallback = notices.Single(args => ((IReadOnlyList<Guid>)args[4]!).Contains(unavailable));
        fallback[3].Should().Be($"Coverage gap: Rota on {DateIn("en")}");
        var translated = notices.Single(args => ((IReadOnlyList<Guid>)args[4]!).Contains(spanish[0]));
        ((IReadOnlyList<Guid>)translated[4]!).Should().BeEquivalentTo(spanish);
        translated[3].Should().Be($"Falta de cobertura: Rota el {DateIn("es")}");
    }

    [HumansFact]
    public async Task BailAsync_DropsBelowMinimum_SendsCoverageGapNotice()
    {
        // MinVolunteers=2 with exactly 2 Confirmed: either bail drops it below min.
        var (_, rota, _, userA, _) = await SeedScenarioAsync(
            minVolunteers: 2, maxVolunteers: 5);
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));

        var signupA = await ShiftsDb.ShiftSignups.FirstAsync(s => s.UserId == userA);

        var result = await _service.BailAsync(signupA.Id, userA, reason: null);
        result.Success.Should().BeTrue();

        await _notificationService.Received(1).SendAsync(
            ShiftsNotificationSources.ShiftCoverageGap,
            NotificationClass.Actionable,
            NotificationPriority.High,
            Arg.Any<string>(),
            Arg.Is<IReadOnlyList<Guid>>(c => c.Contains(coordinatorId)),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task Bail_CoverageAlertsRequireConfirmedSignup(bool range, bool confirmed)
    {
        var (_, rota, shift, userA, _) = await SeedScenarioAsync(
            minVolunteers: 2, maxVolunteers: 5);
        rota.Period = RotaPeriod.Build;
        shift.IsAllDay = true;
        shift.DayOffset = -2;
        var signup = await ShiftsDb.ShiftSignups.FirstAsync(
            s => s.UserId == userA);
        signup.Status = confirmed ? SignupStatus.Confirmed : SignupStatus.Pending;
        signup.SignupBlockId = Guid.NewGuid();
        await ShiftsDb.SaveChangesAsync();
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));

        if (range)
        {
            var result = await _service.As(Caller, userA).BailRangeAsync(signup.SignupBlockId.Value);
            result.ErrorKey.Should().BeNull();
        }
        else
        {
            var result = await _service.BailAsync(signup.Id, userA, reason: null);
            result.Success.Should().BeTrue();
        }

        signup.Status.Should().Be(SignupStatus.Bailed);
        // A pending withdrawal leaves staffing unchanged. A confirmed withdrawal
        // reduces it below the minimum. Routine activity has no inbox delivery.
        var sources = _notificationService.ReceivedCalls()
            .Select(call => (NotificationSourceDefinition)call.GetArguments()[0]!).ToList();
        sources.Should().NotContain(ShiftsNotificationSources.ShiftSignupChange);
        if (confirmed)
            sources.Should().ContainSingle(source => source == ShiftsNotificationSources.ShiftCoverageGap);
        else
            sources.Should().NotContain(ShiftsNotificationSources.ShiftCoverageGap);
    }

    [HumansFact]
    public async Task BailAsync_StaysAtMinimum_SendsNoNotice()
    {
        // MinVolunteers=1 with 2 Confirmed: one bail leaves it at min, so no coverage gap.
        var (_, rota, _, userA, _) = await SeedScenarioAsync(
            minVolunteers: 1, maxVolunteers: 5);
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));

        var signupA = await ShiftsDb.ShiftSignups.FirstAsync(s => s.UserId == userA);

        var result = await _service.BailAsync(signupA.Id, userA, reason: null);
        result.Success.Should().BeTrue();

        await _notificationService.DidNotReceive().SendAsync(
            ShiftsNotificationSources.ShiftCoverageGap,
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(),
            Arg.Any<IReadOnlyList<Guid>>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task RemoveAsync_DropsBelowMinimum_SendsCoverageGapNotice(bool longName)
    {
        // MinVolunteers=2 with exactly 2 Confirmed: either removal drops it below min.
        var (_, rota, _, userA, _) = await SeedScenarioAsync(
            minVolunteers: 2, maxVolunteers: 5);
        if (longName)
        {
            rota.Name = new string('x', 168) + "😀" + new string('x', 86);
            await ShiftsDb.SaveChangesAsync();
        }
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinatorId));

        var signupA = await ShiftsDb.ShiftSignups.FirstAsync(s => s.UserId == userA);

        var result = await _service.As(Caller, Guid.NewGuid()).RemoveSignupAsync(signupA.Id, reason: null);
        result.Success.Should().BeTrue();

        await _notificationService.Received(1).SendAsync(
            ShiftsNotificationSources.ShiftCoverageGap,
            NotificationClass.Actionable,
            NotificationPriority.High,
            Arg.Any<string>(),
            Arg.Is<IReadOnlyList<Guid>>(c => c.Contains(coordinatorId)),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
        if (longName)
        {
            var notices = _notificationService.ReceivedCalls().Select(call => call.GetArguments()).ToList();
            notices.Should().HaveCount(1);
            foreach (var args in notices)
            {
                if ((NotificationSourceDefinition)args[0]! == ShiftsNotificationSources.ShiftCoverageGap)
                {
                    args[3].Should().Be($"Coverage gap: {rota.Name} on {Calendars[rota.EventSettingsId].GateOpeningDate.PlusDays(signupA.Shift.DayOffset).ToWeekdayDayMonth()}");
                    args[5].Should().Be("Only 1/2 humans confirmed.");
                }
                else
                {
                    args[3].Should().Be($"Shift signup change: {rota.Name}");
                    ((string)args[5]!).Should().Contain(rota.Name);
                }
            }
        }
    }

    [HumansFact]
    public async Task Bail_ExistingGap_DoesNotRenewPrompt()
    {
        var (_, rota, shift, first, second) = await SeedScenarioAsync(2, 5);
        var coordinator = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinator));
        var signups = await ShiftsDb.ShiftSignups.ToListAsync();
        await _service.BailAsync(signups.Single(signup => signup.UserId == first).Id, first, null);
        await _service.BailAsync(signups.Single(signup => signup.UserId == second).Id, second, null);
        var notice = _notificationService.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        notice[9].Should().Be(shift.Id.ToString());
    }

    [HumansFact]
    public async Task SignUp_RestoredCoverage_ResolvesGapPrompt()
    {
        var (_, rota, shift, first, _) = await SeedScenarioAsync(2, 5);
        var coordinator = Guid.NewGuid();
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, coordinator));
        var signup = await ShiftsDb.ShiftSignups.FirstAsync(signup => signup.UserId == first);
        await _service.BailAsync(signup.Id, first, null);
        var replacement = Guid.NewGuid();
        _users.GetUserInfoAsync(replacement, Arg.Any<CancellationToken>()).Returns(UserFixtures.MakeUserInfo(replacement) with { State = UserState.Active });
        var result = await _service.SignUpAsync(replacement, shift.Id);
        result.Success.Should().BeTrue();
        await _notificationInbox.Received(1).ResolveBySourceKeyAsync(
            ShiftsNotificationSources.ShiftCoverageGap, shift.Id.ToString(), null, CancellationToken.None);
    }

    [HumansFact]
    public async Task NotifyCoverageGap_StartedShift_SendsNothing()
    {
        var (_, rota, shift, first, _) = await SeedScenarioAsync(2, 5);
        _teamService.GetTeamAsync(rota.TeamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(rota.TeamId, Guid.NewGuid()));
        var signup = await ShiftsDb.ShiftSignups.FirstAsync(signup => signup.UserId == first);
        signup.Status = SignupStatus.Bailed;
        await SaveAllAsync();
        Clock.Advance(Duration.FromDays(60));
        await _service.NotifyCoverageGapAsync(signup, shift);
        _notificationService.ReceivedCalls().Should().BeEmpty();
    }

    private async Task<(EventSettings es, Rota rota, Shift shift, Guid userA, Guid userB)>
        SeedScenarioAsync(int minVolunteers, int maxVolunteers)
    {
        var es = new EventSettings
        {
            Id = Guid.NewGuid(),
            IsShiftBrowsingOpen = true,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        Calendars[es.Id] = new TestEventCalendar
        {
            Id = es.Id,
            EventName = "CoverageGap Event",
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = new LocalDate(2026, 7, 1),
            BuildStartOffset = -14,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
            IsActive = true,
        };
        ShiftsDb.EventSettings.Add(es);

        var team = new Team
        {
            Id = Guid.NewGuid(),
            Name = "Dept",
            Slug = "dept",
            SystemTeamType = SystemTeamType.None,
            ParentTeamId = null,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        };
        TeamsDb.Teams.Add(team);

        var rota = new Rota
        {
            Id = Guid.NewGuid(),
            EventSettingsId = es.Id,
            TeamId = team.Id,
            Name = "Coverage Rota",
            Priority = ShiftPriority.Normal,
            Policy = SignupPolicy.Public,
            Period = RotaPeriod.Event,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            EventSettings = es,
        };
        ShiftsDb.Rotas.Add(rota);

        var shift = new Shift
        {
            Id = Guid.NewGuid(),
            RotaId = rota.Id,
            DayOffset = 1,
            StartTime = new LocalTime(10, 0),
            Duration = Duration.FromHours(4),
            MinVolunteers = minVolunteers,
            MaxVolunteers = maxVolunteers,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
            Rota = rota,
        };
        ShiftsDb.Shifts.Add(shift);

        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        ShiftsDb.ShiftSignups.Add(new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            UserId = userA,
            Status = SignupStatus.Confirmed,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        });
        ShiftsDb.ShiftSignups.Add(new ShiftSignup
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            UserId = userB,
            Status = SignupStatus.Confirmed,
            CreatedAt = TestNow,
            UpdatedAt = TestNow,
        });

        await SaveAllAsync();
        return (es, rota, shift, userA, userB);
    }

    [HumansFact]
    public async Task NotifyShiftsReady_CopiedTeam_NotifiesItsCoordinators()
    {
        var teamId = Guid.NewGuid();
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(teamId, coordinatorId));

        await _service.NotifyShiftsReadyAsync(
            [new TeamCopyOutcome(teamId, "Bar", "bar", TeamCopyStatus.Copied, 2, 6)], "Elsewhere 2027");

        var notice = _notificationService.ReceivedCalls().Single().GetArguments();
        notice[0].Should().Be(ShiftsNotificationSources.ShiftsReady);
        notice[1].Should().Be(NotificationClass.Informational);
        notice[3].Should().Be("Your shifts for Elsewhere 2027 are ready to review");
        ((IReadOnlyList<Guid>)notice[4]!).Should().Equal(coordinatorId);
        notice[6].Should().Be("/Teams/bar/Shifts");
    }

    [HumansFact]
    public async Task NotifyShiftsReady_OneTeamFails_OtherTeamsStillNotified()
    {
        var failing = Guid.NewGuid();
        var working = Guid.NewGuid();
        var coordinatorId = Guid.NewGuid();
        _teamService.GetTeamAsync(failing, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<TeamInfo?>(new IOException("Teams unavailable")));
        _teamService.GetTeamAsync(working, Arg.Any<CancellationToken>())
            .Returns(BuildTeamInfoWithCoordinator(working, coordinatorId));

        await _service.NotifyShiftsReadyAsync(
        [
            new TeamCopyOutcome(failing, "Gate", "gate", TeamCopyStatus.Copied, 1, 1),
            new TeamCopyOutcome(working, "Bar", "bar", TeamCopyStatus.Copied, 1, 1),
        ], "Elsewhere 2027");

        var notice = _notificationService.ReceivedCalls().Single().GetArguments();
        notice[6].Should().Be("/Teams/bar/Shifts");
    }

    private static TeamInfo BuildTeamInfoWithCoordinator(Guid teamId, Guid coordinatorUserId) =>
        new(
            teamId, "Team", null, "team",
            IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
            RequiresApproval: false, IsPublicPage: false, IsHidden: false,
            IsPromotedToDirectory: false, CreatedAt: Instant.MinValue,
            Members:
            [
                new(Guid.NewGuid(), coordinatorUserId, string.Empty, null, TeamMemberRole.Coordinator,
                    Instant.MinValue),

            ]);
}
