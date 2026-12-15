using Humans.Permissions.Contracts;
using Humans.Shifts.Domain;
using AwesomeAssertions;
using System.Security.Claims;
using Humans.Shifts.Services.Dtos;
using Humans.Shifts.Services;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Shifts.Controllers;
using Humans.Shifts.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Xunit;
using Humans.Users.Contracts;
using Humans.Users.Domain;
using Humans.Users.Services;

namespace Humans.Shifts.Tests.Controllers;

/// <summary>
/// A user's signups span cycles, so these tests straddle two burns in different time zones:
/// a single-burn fixture would pass even if every row were resolved through the active burn.
/// </summary>
public class ShiftsControllerUserActiveSignupsTests
{
    private static readonly Guid ActiveBurnId = Guid.NewGuid();
    private static readonly Guid PastBurnId = Guid.NewGuid();

    // Madrid (UTC+2 in July) vs Auckland (UTC+13 in January). If the wrong burn were
    // used for a row, both the local time-of-day and the absolute instant would move.
    private static readonly BurnSettingsInfo ActiveBurn =
        MakeBurn(ActiveBurnId, "Nowhere 2026", 2026, "Europe/Madrid", new LocalDate(2026, 7, 9));

    private static readonly BurnSettingsInfo PastBurn =
        MakeBurn(PastBurnId, "Southern 2025", 2025, "Pacific/Auckland", new LocalDate(2025, 1, 15));

    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly IShiftManagement _shiftMgmt = Substitute.For<IShiftManagement>();
    private readonly IBurnSettingsService _burnSettings = Substitute.For<IBurnSettingsService>();
    private readonly IShiftSignupService _signupService = Substitute.For<IShiftSignupService>();
    private readonly IVolunteerTrackingManagement _volunteerTracking = Substitute.For<IVolunteerTrackingManagement>();
    private readonly IShiftRowView _shiftView = Substitute.For<IShiftRowView>();
    private readonly ITeamService _teamService = Substitute.For<ITeamService>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly IStringLocalizer<ShiftsResource> _localizer = Substitute.For<IStringLocalizer<ShiftsResource>>().AddFormatting();
    private readonly IClock _clock = Substitute.For<IClock>();
    private readonly Guid _userId = Guid.NewGuid();

    public ShiftsControllerUserActiveSignupsTests()
    {
        _localizer[Arg.Any<string>()].Returns(ci => new LocalizedString(ci.Arg<string>(), ci.Arg<string>()));
        _clock.GetCurrentInstant().Returns(Instant.FromUtc(2026, 6, 1, 0, 0));

        _burnSettings.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(ActiveBurn);
        _burnSettings.GetByIdAsync(ActiveBurnId, Arg.Any<CancellationToken>()).Returns(ActiveBurn);
        _burnSettings.GetByIdAsync(PastBurnId, Arg.Any<CancellationToken>()).Returns(PastBurn);

        _shiftMgmt.CanManageOrApproveAnyShiftsAsync(Arg.Any<CancellationToken>()).Returns(false);
        _shiftMgmt.GetBrowseShiftsAsync(Arg.Any<ShiftBrowseQuery>(), Arg.Any<CancellationToken>()).Returns([]);
        _shiftMgmt.GetTagsAsync().Returns([]);
        _shiftMgmt.GetDepartmentCoveragePiesAsync(
            Arg.Any<Guid>(), Arg.Any<LocalDate?>(), Arg.Any<LocalDate?>(), ct: Arg.Any<CancellationToken>())
            .Returns([]);
        _shiftMgmt.HasQualifyingCantinaSignupAsync(_userId, Arg.Any<CancellationToken>()).Returns(false);
        _teamService.GetTeamsAsync().Returns(new Dictionary<Guid, TeamInfo>());

        _shiftView.GetUserAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(new ShiftUserView(null, null, [], []));
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mine_BailLocks_FollowTeamApproval(bool closed)
    {
        var now = _clock.GetCurrentInstant();
        var calendar = ActiveBurn with { EarlyEntryClose = closed ? now : now + Duration.FromHours(1) };
        _burnSettings.GetActiveAsync().Returns(calendar);
        var approvedTeam = Guid.NewGuid();
        var otherTeam = Guid.NewGuid();
        var approvedRota = new RotaInfo(Guid.NewGuid(), calendar.Id, approvedTeam, "Gate", null, null,
            ShiftPriority.Normal, SignupPolicy.Public, RotaPeriod.All, true, []);
        var otherRota = approvedRota with { Id = Guid.NewGuid(), TeamId = otherTeam };
        ShiftUserSignup Signup(RotaInfo rota, int day, SignupStatus status) => new(
            new(Guid.NewGuid(), _userId, null, status, now),
            new(Guid.NewGuid(), rota.Id, null, day, new LocalTime(8, 0), 4, 1, 2, false, false, day < 0), rota);
        var approved = Signup(approvedRota, -3, SignupStatus.Confirmed);
        var other = Signup(otherRota, -2, SignupStatus.Confirmed);
        var pending = Signup(otherRota, -1, SignupStatus.Pending);
        var eventDay = Signup(otherRota, 1, SignupStatus.Confirmed);
        _shiftView.GetUserAsync(_userId).Returns(new ShiftUserView(null, null, [], [approved, other, pending, eventDay]));
        _permissions.HasAsync(ShiftsPermissions.Approve, TeamOwner.Of(approvedTeam)).Returns(true);

        var result = await BuildSut().Mine();

        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<MyShiftsViewModel>().Subject;
        var locked = model.Upcoming.Concat(model.Pending).Where(item => item.BailLocked).Select(item => item.Signup.Id);
        locked.Should().BeEquivalentTo(closed ? new[] { other.Id, pending.Id } : []);
        await _permissions.Received(closed ? 1 : 0).HasAsync(ShiftsPermissions.Approve, TeamOwner.Of(approvedTeam));
        await _permissions.Received(closed ? 1 : 0).HasAsync(ShiftsPermissions.Approve, TeamOwner.Of(otherTeam));
    }

    [HumansFact]
    public async Task Index_SignupsInTwoBurns_UseOwnBurn()
    {
        // Same DayOffset + StartTime in both burns: any difference in the rendered
        // instants can only come from the burn each row was resolved against.
        _signupService.GetByUserAsync(_userId, ct: Arg.Any<CancellationToken>()).Returns(
        [
            MakeSignup(ActiveBurnId, "Gate 2026", dayOffset: 1, new LocalTime(10, 0), SignupStatus.Confirmed),
            MakeSignup(PastBurnId, "Bar 2025", dayOffset: 1, new LocalTime(10, 0), SignupStatus.Pending),
        ]);

        var model = await BuildBrowseModelAsync();

        Assert.Equal(2, model.UserActiveSignups.Count);

        var current = model.UserActiveSignups[0];
        Assert.Equal("Gate 2026", current.RotaName);
        Assert.Equal(new LocalDate(2026, 7, 10), current.Date);
        // 2026-07-10 10:00 Europe/Madrid = 08:00Z
        Assert.Equal(Instant.FromUtc(2026, 7, 10, 8, 0), current.AbsoluteStart);

        var past = model.UserActiveSignups[1];
        Assert.Equal("Bar 2025", past.RotaName);
        Assert.Equal(new LocalDate(2025, 1, 16), past.Date);
        // 2025-01-16 10:00 Pacific/Auckland = 2025-01-15 21:00Z
        Assert.Equal(Instant.FromUtc(2025, 1, 15, 21, 0), past.AbsoluteStart);

        // Both rows share one burn id each, so the distinct set is resolved once per
        // burn — never once per row (that would be an N+1).
        await _burnSettings.Received(1).GetByIdAsync(ActiveBurnId, Arg.Any<CancellationToken>());
        await _burnSettings.Received(1).GetByIdAsync(PastBurnId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_ManyRowsInOneBurn_ResolvesThatBurnOnce()
    {
        _signupService.GetByUserAsync(_userId, ct: Arg.Any<CancellationToken>()).Returns(
        [
            MakeSignup(ActiveBurnId, "A", dayOffset: 0, new LocalTime(9, 0), SignupStatus.Confirmed),
            MakeSignup(ActiveBurnId, "B", dayOffset: 1, new LocalTime(9, 0), SignupStatus.Confirmed),
            MakeSignup(ActiveBurnId, "C", dayOffset: 2, new LocalTime(9, 0), SignupStatus.Pending),
        ]);

        var model = await BuildBrowseModelAsync();

        Assert.Equal(3, model.UserActiveSignups.Count);
        await _burnSettings.Received(1).GetByIdAsync(ActiveBurnId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_InactiveOrUnresolvableRows_AreDropped()
    {
        var unknownBurnId = Guid.NewGuid();
        _burnSettings.GetByIdAsync(unknownBurnId, Arg.Any<CancellationToken>()).Returns((BurnSettingsInfo?)null);

        _signupService.GetByUserAsync(_userId, ct: Arg.Any<CancellationToken>()).Returns(
        [
            MakeSignup(ActiveBurnId, "Keeper", dayOffset: 0, new LocalTime(9, 0), SignupStatus.Confirmed),
            MakeSignup(ActiveBurnId, "Bailed", dayOffset: 0, new LocalTime(9, 0), SignupStatus.Bailed),
            MakeSignup(unknownBurnId, "Orphan", dayOffset: 0, new LocalTime(9, 0), SignupStatus.Confirmed),
        ]);

        var model = await BuildBrowseModelAsync();

        Assert.Equal("Keeper", Assert.Single(model.UserActiveSignups).RotaName);
    }

    [HumansFact]
    public async Task BailRange_LocalizesRefusalKeysInTheMembersCulture()
    {
        const string key = "Shifts_BailRange_NotAuthorized";
        using var scope = new Base.Extensions.CultureScope(Base.Extensions.CultureCatalog.DefaultCultureCode);
        var resources = new System.Resources.ResourceManager(typeof(ShiftsResource));
        var translated = resources.GetString(key, System.Globalization.CultureInfo.CurrentUICulture)!;
        _localizer[key].Returns(new LocalizedString(key, translated));
        var blockId = Guid.NewGuid();
        _signupService.BailRangeAsync(blockId).Returns(new BailRangeResult(key));
        var controller = BuildSut();

        (await controller.BailRange(blockId)).Should().BeOfType<RedirectToActionResult>();

        translated.Should().NotBe(key);
        controller.TempData["ErrorMessage"].Should().Be(translated);
        controller.TempData.ContainsKey("SuccessMessage").Should().BeFalse();
    }

    [HumansFact]
    public async Task BailRange_DependencyFaultIsNotDisplayedAsMemberFeedback()
    {
        var blockId = Guid.NewGuid();
        var fault = new InvalidOperationException("database diagnostic");
        _signupService.BailRangeAsync(blockId)
            .Returns(Task.FromException<BailRangeResult>(fault));
        var controller = BuildSut();

        var action = () => controller.BailRange(blockId);

        (await action.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(fault);
        controller.TempData.Should().BeEmpty();
    }

    private async Task<ShiftBrowseViewModel> BuildBrowseModelAsync()
    {
        var ctrl = BuildSut();
        var result = await ctrl.Index(departmentId: null, fromDate: null, toDate: null, period: null);
        return Assert.IsType<ShiftBrowseViewModel>(Assert.IsType<ViewResult>(result).Model);
    }

    private ShiftsController BuildSut()
    {
        _userService.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>()).Returns(MakeUserInfo(_userId));

        var ctrl = new ShiftsController(
            _shiftMgmt, _burnSettings, _signupService, _volunteerTracking, _shiftView, _teamService,
            _userService, _localizer, _clock,
            new ShiftBrowsePageBuilder(_shiftMgmt, _burnSettings, _teamService),
            NullLogger<ShiftsController>.Instance,
            TestShiftsCaller.CreateReader(_userId, _userService, _burnSettings, _shiftView, _permissions));

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "test")),
        };
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        http.RequestServices = services.BuildServiceProvider();
        ctrl.ControllerContext = new ControllerContext { HttpContext = http };
        ctrl.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        ctrl.Url = Substitute.For<IUrlHelper>();
        return ctrl;
    }

    // The service resolves each signup against its own burn; the summary carries the
    // resolved instants. An unknown burn id still gets instants (off the active burn)
    // so only the controller's burn lookup can drop it.
    private static ShiftSignupSummary MakeSignup(
        Guid burnId, string rotaName, int dayOffset, LocalTime start, SignupStatus status)
    {
        var burn = burnId == PastBurnId ? PastBurn : ActiveBurn;
        var shift = new Shift { Id = Guid.NewGuid(), DayOffset = dayOffset, StartTime = start, Duration = Duration.FromHours(4) };
        return new ShiftSignupSummary(
            Id: Guid.NewGuid(), ShiftId: shift.Id, SignupBlockId: null, Status: status,
            RotaName: rotaName, RotaDescription: null, RotaPracticalInfo: null,
            TeamId: Guid.NewGuid(), EventSettingsId: burnId,
            Date: burn.GateOpeningDate.PlusDays(dayOffset), Period: ShiftPeriod.Event,
            IsAllDay: false, WindowStart: start, WindowEnd: start.PlusHours(4), DurationHours: 4,
            ShiftDescription: null,
            AbsoluteStart: shift.GetAbsoluteStart(burn), AbsoluteEnd: shift.GetAbsoluteEnd(burn));
    }

    private static BurnSettingsInfo MakeBurn(
        Guid id, string name, int year, string timeZoneId, LocalDate gateOpening) =>
        new(
            Id: id,
            EventName: name,
            Year: year,
            TimeZoneId: timeZoneId,
            GateOpeningDate: gateOpening,
            BuildStartOffset: -7,
            EventEndOffset: 4,
            StrikeEndOffset: 6,
            FirstCrewStartOffset: -25,
            SetupWeekStartOffset: -16,
            PreEventWeekStartOffset: -9,
            FinishingWeekendStartOffset: -4,
            EarlyEntryCapacity: new Dictionary<int, int>(),
            BarriosEarlyEntryAllocation: null,
            EarlyEntryClose: null,
            IsShiftBrowsingOpen: true);

    private static UserInfo MakeUserInfo(Guid userId) =>
        UserInfoFactory.Create(
            user: new User
            {
                Id = userId,
                BurnerName = "Burner",
                FirstName = "First",
                LastName = "Last",
                PreferredLanguage = "en",
                CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
                State = UserState.Active,
            },
            userEmails: [],
            externalLogins: [],
            profile: new Profile
            {
                UserId = userId,
                CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
                UpdatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            },
            contactFields: [],
            profileLanguages: [],
            volunteerHistory: []);
}
