using Humans.Base.Extensions;
using Humans.Shifts.Contracts;
using Humans.Shifts.Models;
using Humans.Shifts.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Shifts.ViewComponents;

/// <summary>Shows sample rotas and shifts alongside the viewer's own signup summary.</summary>
internal sealed class ShiftsGalleryViewComponent(IStringLocalizer<ShiftsResource> localizer) : ViewComponent
{
    public IViewComponentResult Invoke()
    {
        var date = new LocalDate(2026, 8, 24);
        var settings = new BurnSettingsInfo(
            Guid.Empty, localizer["Shifts_Gallery_SampleEvent"].Value, date.Year, "Europe/Madrid", date,
            BuildStartOffset: -14, EventEndOffset: 6, StrikeEndOffset: 13,
            FirstCrewStartOffset: -14, SetupWeekStartOffset: -7, PreEventWeekStartOffset: -5,
            FinishingWeekendStartOffset: -2, EarlyEntryCapacity: new Dictionary<int, int>(),
            BarriosEarlyEntryAllocation: null, EarlyEntryClose: null, IsShiftBrowsingOpen: true);
        var rota = new RotaInfo(
            Guid.Empty, Guid.Empty, Guid.Empty, localizer["Shifts_Gallery_GateSupport"].Value,
            localizer["Shifts_Gallery_RotaDescription"].Value,
            localizer["Shifts_Gallery_PracticalInfo"].Value,
            ShiftPriority.Normal, SignupPolicy.Public, RotaPeriod.Event, true, []);
        var morning = new ShiftInfo(
            Guid.NewGuid(), rota.Id, null, 0, new LocalTime(10, 0), 2, 2, 4,
            AdminOnly: false, IsAllDay: false, IsEarlyEntry: false);
        var afternoon = morning with { Id = Guid.NewGuid(), StartTime = new LocalTime(14, 0) };
        var table = new EventRotaTableViewModel
        {
            EventSettings = settings,
            Shifts = [SampleRow(morning, settings, confirmed: 1), SampleRow(afternoon, settings, confirmed: 4)],
            UserSignupShiftIds = [morning.Id],
            UserSignupStatuses = new Dictionary<Guid, SignupStatus> { [morning.Id] = SignupStatus.Pending },
        };

        return View(new ShiftsGalleryViewModel(UserClaimsPrincipal.GetUserId(), rota, table));
    }

    private static ShiftDisplayItem SampleRow(ShiftInfo shift, BurnSettingsInfo settings, int confirmed) => new()
    {
        Shift = shift,
        AbsoluteStart = shift.GetAbsoluteStart(settings),
        Period = shift.GetShiftPeriod(settings),
        ConfirmedCount = confirmed,
        RemainingSlots = shift.MaxVolunteers - confirmed,
    };
}

internal sealed record ShiftsGalleryViewModel(Guid? CurrentUserId, RotaInfo Rota, EventRotaTableViewModel Table);
