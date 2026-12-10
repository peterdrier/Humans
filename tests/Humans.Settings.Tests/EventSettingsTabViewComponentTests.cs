using Humans.Settings.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Settings.Contracts;
using Humans.Settings.Services;
using Humans.Settings.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NodaTime;
using NSubstitute;

namespace Humans.Settings.Tests;

/// <summary>
/// The /Settings#event tab never hides for a non-admin, but a
/// non-admin must get the read-only model — no form to POST from.
/// </summary>
public sealed class EventSettingsTabViewComponentTests
{
    private readonly ISettingsWriteService _settings = Substitute.For<ISettingsWriteService>();
    private readonly IAuthorizationService _authorization = Substitute.For<IAuthorizationService>();

    private static EventSettingsInfo MakeInfo() =>
        new(
            Id: Guid.NewGuid(),
            EventName: "Nowhere 2026",
            Year: 2026,
            TimeZoneId: "Europe/Madrid",
            GateOpeningDate: new LocalDate(2026, 7, 9),
            BuildStartOffset: -25,
            EventEndOffset: 6,
            StrikeEndOffset: 9,
            EarlyEntryCapacity: new Dictionary<int, int>(),
            BarriosEarlyEntryAllocation: null,
            EarlyEntryClose: null,
            Status: EventSettingsStatus.Active);

    private async Task<EventSettingsTabViewModel> InvokeAsAsync(
        bool authorized, string? eventQuery = null, EventSettingsInfo? active = null, EventSettingsViewModel? rejected = null)
    {
        _settings.GetActiveEventSettings().Returns(active ?? MakeInfo());
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<string>())
            .Returns(authorized ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        var httpContext = new DefaultHttpContext();
        if (eventQuery is not null)
            httpContext.Request.QueryString = new QueryString($"?event={eventQuery}");

        var viewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary());
        if (rejected is not null) viewData[nameof(EventSettingsViewModel)] = rejected;
        var sut = new EventSettingsTabViewComponent(_settings, _authorization)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = httpContext, ViewData = viewData },
            },
        };

        var result = await sut.InvokeAsync();
        return (EventSettingsTabViewModel)((ViewViewComponentResult)result).ViewData!.Model!;
    }

    [HumansFact]
    public async Task InvokeAsync_NonAdmin_GetsTheReadOnlyModel()
    {
        var model = await InvokeAsAsync(authorized: false);

        model.CanEdit.Should().BeFalse();
        model.Settings.Should().NotBeNull("the read-only view still needs the values to display");
    }

    [HumansFact]
    public async Task InvokeAsync_RejectedForm_PreservesSubmission()
    {
        var rejected = new EventSettingsViewModel { EventName = "Unsaved changes", EarlyEntryCapacityJson = "{" };

        var model = await InvokeAsAsync(authorized: true, rejected: rejected);

        model.Settings.Should().BeSameAs(rejected);
        _settings.DidNotReceive().GetActiveEventSettings();
    }

    [HumansFact]
    public async Task InvokeAsync_NonAdmin_IgnoresRejectedForm()
    {
        var active = MakeInfo();
        var rejected = new EventSettingsViewModel { EventName = "Unsaved changes" };

        var model = await InvokeAsAsync(authorized: false, active: active, rejected: rejected);

        model.Settings!.EventName.Should().Be(active.EventName);
        model.CanEdit.Should().BeFalse();
    }

    [HumansFact]
    public async Task InvokeAsync_Admin_GetsTheEditableModel()
    {
        var model = await InvokeAsAsync(authorized: true);

        model.CanEdit.Should().BeTrue();
    }

    [HumansFact]
    public async Task InvokeAsync_AdminQueriesEvent_GetsNamedRow()
    {
        var namedId = Guid.NewGuid();
        var namedRow = MakeInfo() with { Id = namedId, EventName = "Named row" };
        _settings.GetEventSettingsByIdAsync(namedId, Arg.Any<CancellationToken>()).Returns(namedRow);

        var model = await InvokeAsAsync(authorized: true, eventQuery: namedId.ToString());

        model.Settings!.Id.Should().Be(namedId);
        _settings.DidNotReceive().GetActiveEventSettings();
    }

    [HumansFact]
    public async Task InvokeAsync_NonAdminQueriesEvent_GetsActiveRow()
    {
        // A non-admin must never see anything other than the active row, even if
        // they carry the same ?event= a link gave an admin.
        var namedId = Guid.NewGuid();
        var active = MakeInfo();
        _settings.GetEventSettingsByIdAsync(namedId, Arg.Any<CancellationToken>())
            .Returns(MakeInfo() with { Id = namedId, EventName = "Named row" });

        var model = await InvokeAsAsync(authorized: false, eventQuery: namedId.ToString(), active: active);

        model.Settings!.Id.Should().Be(active.Id);
        await _settings.DidNotReceive().GetEventSettingsByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task InvokeAsync_AdminQueriesMissingRow_GetsActiveRow()
    {
        var missingId = Guid.NewGuid();
        var active = MakeInfo();
        _settings.GetEventSettingsByIdAsync(missingId, Arg.Any<CancellationToken>())
            .Returns((EventSettingsInfo?)null);

        var model = await InvokeAsAsync(authorized: true, eventQuery: missingId.ToString(), active: active);

        model.Settings!.Id.Should().Be(active.Id);
    }

    private async Task<EventSettingsTabViewModel> InvokeWithNoActiveEventAsync(bool authorized)
    {
        _settings.GetActiveEventSettings().Returns((EventSettingsInfo?)null);
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<string>())
            .Returns(authorized ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        var sut = new EventSettingsTabViewComponent(_settings, _authorization)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext() },
            },
        };

        var result = await sut.InvokeAsync();
        return (EventSettingsTabViewModel)((ViewViewComponentResult)result).ViewData!.Model!;
    }

    [HumansFact]
    public async Task InvokeAsync_NonAdminNoActiveEvent_GetsNullModel()
    {
        var model = await InvokeWithNoActiveEventAsync(authorized: false);

        model.Settings.Should().BeNull();
    }

    [HumansFact]
    public async Task InvokeAsync_AdminNoActiveEvent_GetsBlankForm()
    {
        // Settings mints event ids, so an admin with nothing configured gets a blank form, not
        // a dead end.
        var model = await InvokeWithNoActiveEventAsync(authorized: true);

        model.Settings.Should().NotBeNull();
        model.Settings!.Id.Should().BeNull();
    }

    [HumansFact]
    public async Task InvokeAsync_AdminAsksNewEvent_GetsNextYear()
    {
        var latest = MakeInfo() with { Status = EventSettingsStatus.Inactive, EarlyEntryClose = Instant.FromUtc(2026, 7, 4, 12, 0) };
        _settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([latest]);

        var model = await InvokeAsAsync(authorized: true, eventQuery: "new");

        model.Settings!.Id.Should().BeNull();
        model.Settings.EventName.Should().Be("Nowhere 2027");
        model.Settings.GateOpeningDate.Should().Be("2027-07-09");
        model.Settings.StrikeEndOffset.Should().Be(9);
        model.Settings.EarlyEntryClose.Should().BeNull();
        model.Settings.IsActive.Should().BeFalse();
        model.Events.Should().ContainSingle();
        _settings.DidNotReceive().GetActiveEventSettings();
    }

    [HumansFact]
    public async Task InvokeAsync_NonAdmin_GetsNoEventList()
    {
        var model = await InvokeAsAsync(authorized: false);

        model.Events.Should().BeEmpty();
        await _settings.DidNotReceive().GetAllEventSettingsAsync(Arg.Any<CancellationToken>());
    }
}
