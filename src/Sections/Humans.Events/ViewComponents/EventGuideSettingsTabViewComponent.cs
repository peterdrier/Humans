using Humans.Events.Models;
using Humans.Events.Services;
using Humans.Settings.Contracts;
using Microsoft.AspNetCore.Mvc;
using static Humans.Events.Helpers.EventsTimeHelpers;

namespace Humans.Events.ViewComponents;

/// <summary>Every viewer who reaches this tab may edit: it is gated on <c>EventsPolicies.Manage</c>.</summary>
internal sealed class EventGuideSettingsTabViewComponent(IEventManagement guide, ISettingsService settingsService) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var existing = await guide.GetGuideSettingsAsync();
        var active = settingsService.GetActiveEventSettings();
        IReadOnlyList<EventSettingsInfo> eventSettingsOptions = active is null ? [] : [active];

        if (existing == null)
        {
            return View(new GuideSettingsViewModel
            {
                AvailableEventSettings = eventSettingsOptions,
                MaxPrintSlots = 100
            });
        }

        var eventSettings = await settingsService.GetEventSettingsByIdAsync(existing.EventSettingsId);
        var tz = eventSettings?.TimeZone;
        return View(new GuideSettingsViewModel
        {
            Id = existing.Id,
            EventSettingsId = existing.EventSettingsId,
            SubmissionOpenAt = ToLocalDateTime(existing.SubmissionOpenAt, tz),
            SubmissionCloseAt = ToLocalDateTime(existing.SubmissionCloseAt, tz),
            GuidePublishAt = ToLocalDateTime(existing.GuidePublishAt, tz),
            MaxPrintSlots = existing.MaxPrintSlots,
            AvailableEventSettings = eventSettingsOptions,
            TimeZoneId = eventSettings?.TimeZoneId
        });
    }
}
