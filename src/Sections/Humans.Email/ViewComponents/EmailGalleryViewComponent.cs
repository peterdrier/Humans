using Humans.Email.Contracts;
using Humans.Email.Models;
using Microsoft.AspNetCore.Mvc;
using NodaTime;

namespace Humans.Email.ViewComponents;

/// <summary>The widget gallery's sample communication preferences.</summary>
internal sealed class EmailGalleryViewComponent(IClock clock) : ViewComponent
{
    public IViewComponentResult Invoke() => View(new CommunicationPreferencesViewModel
    {
        Categories = CategoryPreferenceItem.ForActiveCategories(
            [new(MessageCategory.Marketing, false, true, "Profile", Instant.FromUtc(2026, 6, 1, 12, 0))],
            new HashSet<MessageCategory>()),
        TicketingYear = clock.GetCurrentInstant().InUtc().Year,
    });
}
