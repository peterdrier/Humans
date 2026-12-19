using Humans.Events.Models;
using Humans.Events.Services;
using Humans.Settings.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using static Humans.Events.Helpers.EventsTimeHelpers;

namespace Humans.Events.ViewComponents;

/// <summary>The tab requires <c>EventsPolicies.Manage</c>. Its save route also requires the guide to be enabled.</summary>
internal sealed class EventGuideSettingsTabViewComponent(
    IEventManagement guide,
    ISettingsService settingsService,
    IConfiguration configuration) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        // Settings is a separate route. Its tab remains visible to operators even when Events returns 404.
        if (!configuration.GetValue<bool>("Features:Events"))
            return Content("Features:Events = false");

        var existing = await guide.GetGuideSettingsAsync();
        var active = settingsService.GetActiveEventSettings();
        IReadOnlyList<EventSettingsInfo> eventSettingsOptions = active is null ? [] : [active];

        if (existing == null)
        {
            return View(new GuideSettingsViewModel
            {
                AvailableEventSettings = eventSettingsOptions,
                MaxPrintSlots = 100,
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
            TimeZoneId = eventSettings?.TimeZoneId,
        });
    }
}
