using Humans.Tickets.Contracts;
using Humans.YoungAdult.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.YoungAdult.ViewComponents;

/// <summary>Fills Tickets' <see cref="ITicketsBuyBanner"/> slot: shown while the check is on offer to the person.</summary>
internal sealed class YoungAdultBannerViewComponent(
    YoungAdultService youngAdult, ILogger<YoungAdultBannerViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(Guid userId)
    {
        try
        {
            return await youngAdult.OffersCheckAsync(userId) ? View() : Content(string.Empty);
        }
        catch (Exception ex)
        {
            // A banner failure must not stop anyone buying a ticket.
            logger.LogError(ex, "Failed to evaluate the young-adult banner for user {UserId}", userId);
            return Content(string.Empty);
        }
    }
}
