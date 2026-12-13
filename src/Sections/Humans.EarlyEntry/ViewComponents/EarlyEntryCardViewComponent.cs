using Humans.Base.Enums;
using Humans.EarlyEntry.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Humans.EarlyEntry.ViewComponents;

/// <summary>The member's own early-entry date, on their own profile sidebar, whether or not they hold a ticket yet.</summary>
public sealed class EarlyEntryCardViewComponent(IEarlyEntryService earlyEntry) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(Guid userId, ProfileCardViewMode viewMode)
    {
        if (viewMode != ProfileCardViewMode.Self)
            return Content(string.Empty);

        var row = await earlyEntry.GetForUserAsync(userId);
        return row is null ? Content(string.Empty) : View(row.EarliestEntryDate);
    }
}
