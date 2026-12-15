using Humans.Calendar.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Calendar.ViewComponents;

/// <summary>The widget gallery's sample calendar feed.</summary>
internal sealed class CalendarGalleryViewComponent(IStringLocalizer<CalendarResource> localizer) : ViewComponent
{
    public IViewComponentResult Invoke() => View(new UserCalendarViewModel
    {
        HasFeedToken = true,
        Items =
        [
            new CalendarFeedItem(
                "sample-shift@example.org", "Shifts", localizer["Calendar_Gallery_Shift"].Value, null,
                Instant.FromUtc(2026, 6, 1, 10, 0), Instant.FromUtc(2026, 6, 1, 12, 0),
                localizer["Calendar_Gallery_Workshop"].Value, null),
        ],
    });
}
