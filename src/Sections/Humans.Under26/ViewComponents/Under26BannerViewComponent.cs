using Humans.Tickets.Contracts;
using Humans.Under26.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Under26.ViewComponents;

/// <summary>Fills Tickets' <see cref="ITicketsBuyBanner"/> slot: shown while the check is on offer to the person.</summary>
internal sealed class Under26BannerViewComponent(
    Under26Service under26, ILogger<Under26BannerViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(Guid userId)
    {
        try
        {
            return await under26.OffersCheckAsync(userId) ? View() : Content(string.Empty);
        }
        catch (Exception ex)
        {
            // A banner failure must not stop anyone buying a ticket.
            logger.LogError(ex, "Failed to evaluate the under-26 banner for user {UserId}", userId);
            return Content(string.Empty);
        }
    }
}
