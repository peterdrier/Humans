using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Settings.Contracts;
using Humans.Shifts.Contracts;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Dtos;
using Humans.Shifts.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Shifts.Tests.ViewComponents;

public sealed class CommunityShiftActivityViewComponentTests
{
    private static readonly Instant Today = Instant.FromUtc(2026, 6, 1, 0, 0);

    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly IShiftRotaRows _rows = Substitute.For<IShiftRotaRows>();

    [HumansFact]
    public async Task InvokeAsync_ActiveEvent_CountsSignupsOnCompleteUtcDays()
    {
        var active = new EventSettingsInfo(
            Id: Guid.NewGuid(), EventName: "Burn", Year: 2026, TimeZoneId: "Europe/Madrid",
            GateOpeningDate: new LocalDate(2026, 7, 1), BuildStartOffset: -14, EventEndOffset: 6,
            StrikeEndOffset: 9, EarlyEntryCapacity: new Dictionary<int, int>(),
            BarriosEarlyEntryAllocation: null, EarlyEntryClose: null);
        _settings.GetActiveEventSettings().Returns(active);
        _rows.GetRotaRowsAsync().Returns(
        [
            Row(active.Id, Signup(-28, SignupStatus.Confirmed), Signup(-28, SignupStatus.Cancelled),
                Signup(0, SignupStatus.Pending) with { CreatedAt = Today - Duration.FromHours(1) },
                Signup(0, SignupStatus.Confirmed),
                Signup(-29, SignupStatus.Confirmed)),
            Row(Guid.NewGuid(), Signup(-1, SignupStatus.Confirmed)),
        ]);

        var result = await Build(allowed: true).InvokeAsync();

        var tag = result.Should().BeOfType<HtmlContentViewComponentResult>().Which.EncodedContent
            .Should().BeOfType<TagBuilder>().Which;
        tag.Attributes["data-counts"]!.Split(',').Should().Equal(["2", .. Enumerable.Repeat("0", 26), "1"]);
    }

    [HumansFact]
    public async Task InvokeAsync_NoActiveEvent_OmitsSeries()
    {
        _settings.GetActiveEventSettings().Returns((EventSettingsInfo?)null);

        var result = await Build(allowed: true).InvokeAsync();

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        await _rows.DidNotReceive().GetRotaRowsAsync();
    }

    [HumansFact]
    public async Task InvokeAsync_OutsideBoardOrAdmin_SkipsActivityRead()
    {
        var result = await Build(allowed: false).InvokeAsync();

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        _settings.DidNotReceive().GetActiveEventSettings();
    }

    private CommunityShiftActivityViewComponent Build(bool allowed)
    {
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.BoardOrAdmin)
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        return new CommunityShiftActivityViewComponent(
            authorization, _settings, _rows, new FakeClock(Today),
            NullLogger<CommunityShiftActivityViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext() },
            },
        };
    }

    private static ShiftAdminSignup Signup(int dayOffset, SignupStatus status) =>
        new(Guid.NewGuid(), Guid.NewGuid(), null, status, Today + Duration.FromDays(dayOffset));

    private static ShiftAdminRota Row(Guid eventId, params ShiftAdminSignup[] signups)
    {
        var rota = new RotaInfo(Guid.NewGuid(), eventId, Guid.NewGuid(), "Gate", null, null,
            ShiftPriority.Normal, SignupPolicy.Public, RotaPeriod.Event, true, []);
        var shift = new ShiftInfo(Guid.NewGuid(), rota.Id, null, 0, new LocalTime(10, 0), 4, 1, 2,
            false, false, false);
        return new ShiftAdminRota(rota, [new ShiftAdminShift(shift, signups)]);
    }
}
