using System.Security.Claims;
using AwesomeAssertions;
using Humans.Settings.Contracts;
using Humans.Shifts.Contracts;
using Humans.Shifts.Controllers;
using Humans.Shifts.Models;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Dtos;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using NSubstitute;

namespace Humans.Shifts.Tests.Controllers;

public sealed class ShiftCopyAdminControllerTests
{
    private readonly IShiftManagement _shiftMgmt = Substitute.For<IShiftManagement>();
    private readonly IBurnSettingsService _burnSettings = Substitute.For<IBurnSettingsService>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly ShiftCopyAdminController _controller;
    private readonly BurnSettingsInfo _active;
    private readonly Guid _actorId = Guid.NewGuid();

    public ShiftCopyAdminControllerTests()
    {
        var calendar = new TestEventCalendar
        {
            EventName = "Elsewhere 2027",
            Year = 2027,
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = new LocalDate(2027, 7, 12),
            BuildStartOffset = -14,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
            IsActive = true,
        };
        _active = new BurnSettingsInfo(
            Id: calendar.Id, EventName: calendar.EventName, Year: 2027, TimeZoneId: "Europe/Madrid",
            GateOpeningDate: calendar.GateOpeningDate, BuildStartOffset: -14, EventEndOffset: 6, StrikeEndOffset: 9,
            FirstCrewStartOffset: -14, SetupWeekStartOffset: -10, PreEventWeekStartOffset: -7,
            FinishingWeekendStartOffset: -3, EarlyEntryCapacity: new Dictionary<int, int>(),
            BarriosEarlyEntryAllocation: null, EarlyEntryClose: null, IsShiftBrowsingOpen: false);
        _burnSettings.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(_active);
        _settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            Event("Elsewhere 2025", new LocalDate(2025, 7, 14)),
            calendar.ToInfo(),
            Event("Elsewhere 2026", new LocalDate(2026, 7, 13)),
        ]);
        _shiftMgmt.GetDepartmentsWithRotasAsync(_active.Id, Arg.Any<CancellationToken>())
            .Returns(new List<(Guid TeamId, string TeamName)>());

        _controller = new ShiftCopyAdminController(Substitute.For<IUserService>(), _shiftMgmt, _burnSettings, _settings)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, _actorId.ToString())], "test")),
                },
            },
        };
    }

    [HumansFact]
    public async Task Index_ActiveEvent_ListsEarlierEventsNewestFirst()
    {
        var model = Model(await _controller.Index());

        model.Sources.Select(s => s.Name).Should().Equal("Elsewhere 2026", "Elsewhere 2025");
    }

    [HumansFact]
    public async Task Index_TeamRotas_CountsPublishedOfTotal()
    {
        var teamId = Guid.NewGuid();
        _shiftMgmt.GetDepartmentsWithRotasAsync(_active.Id, Arg.Any<CancellationToken>())
            .Returns(new List<(Guid TeamId, string TeamName)> { (teamId, "Bar") });
        _shiftMgmt.GetRotasByDepartmentAsync(teamId, _active.Id, Arg.Any<CancellationToken>())
            .Returns([Rota(teamId, visible: true), Rota(teamId, visible: false), Rota(teamId, visible: false)]);

        var model = Model(await _controller.Index());

        model.Teams.Should().ContainSingle().Which.Should().Be(new TeamPublishedRow("Bar", 1, 3));
    }

    [HumansFact]
    public async Task Copy_Post_RendersResultFromService()
    {
        var sourceId = Guid.NewGuid();
        var result = new RotaCopyResult(null, [], [new DroppedShift("Bar", "Rota", 5)], []);
        _shiftMgmt.CopyEventRotasAsync(sourceId, _actorId, Arg.Any<CancellationToken>()).Returns(result);

        var model = Model(await _controller.Copy(sourceId));

        model.Result.Should().BeSameAs(result);
    }

    private static ShiftCopyViewModel Model(IActionResult action) =>
        (ShiftCopyViewModel)((ViewResult)action).Model!;

    private static EventSettingsInfo Event(string name, LocalDate gateOpening) =>
        new TestEventCalendar
        {
            EventName = name,
            Year = gateOpening.Year,
            TimeZoneId = "Europe/Madrid",
            GateOpeningDate = gateOpening,
            BuildStartOffset = -14,
            EventEndOffset = 6,
            StrikeEndOffset = 9,
        }.ToInfo();

    private static ShiftAdminRota Rota(Guid teamId, bool visible) =>
        new(new RotaInfo(Guid.NewGuid(), Guid.NewGuid(), teamId, "Rota", null, null, ShiftPriority.Normal,
            SignupPolicy.Public, RotaPeriod.Event, visible, []), []);
}
