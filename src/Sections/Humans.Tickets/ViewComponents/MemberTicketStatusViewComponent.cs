using Humans.Base.Extensions;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Humans.Tickets.ViewComponents;

/// <summary>
/// Shows Humans-issued holdings and current participation; historical vendor holdings stay on the profile.
/// Renders nothing off season unless a sale is open in Humans.
/// </summary>
public sealed class MemberTicketStatusViewComponent(
    ITicketService ticketService,
    ISettingsService settingsService,
    IOptions<TicketVendorSettings> ticketSettings,
    ILogger<MemberTicketStatusViewComponent> logger) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (UserClaimsPrincipal.GetUserId() is not { } userId)
        {
            return Content(string.Empty);
        }

        var activeEvent = settingsService.GetActiveEventSettings();
        // Resolved per call: the checkout service is internal, and a public view component cannot name it in its
        // constructor.
        var checkout = HttpContext.RequestServices.GetRequiredService<Services.Checkout.ITicketCheckoutService>();
        var allSettings = await checkout.ListTicketingSettingsAsync();
        var sellsInHumans = allSettings.Any(e => e.Mode is Domain.Checkout.TicketSalesMode.Open or Domain.Checkout.TicketSalesMode.ResaleOnly)
            || (allSettings.Any(e => e.Mode == Domain.Checkout.TicketSalesMode.InvitedOnly)
                && (await checkout.GetBuyPagesAsync(userId)).Any(p => p.Ticketing.Mode == Domain.Checkout.TicketSalesMode.InvitedOnly));
        // An open sale wins over off season: this card is the members' way to the buy page.
        if (activeEvent?.IsOffSeason == true && !sellsInHumans)
        {
            return Content(string.Empty);
        }

        var humansTickets = await checkout.GetHeldTicketCountAsync(userId);
        var eventSettingsId = activeEvent?.Id;

        return View(new MemberTicketStatusViewModel(
            userId,
            ticketSettings.Value.IsConfigured,
            humansTickets,
            eventSettingsId,
            eventSettingsId is null ? null : await ParticipationStatusAsync(userId, eventSettingsId.Value))
        {
            SellsInHumans = sellsInHumans,
        });
    }

    private async Task<ParticipationStatus?> ParticipationStatusAsync(Guid userId, Guid eventSettingsId)
    {
        try
        {
            return (await ticketService.GetParticipationsAsync(userId))
                .FirstOrDefault(p => p.EventSettingsId == eventSettingsId)?.Status;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load participation status for user {UserId}", userId);
            return null;
        }
    }
}

internal sealed record MemberTicketStatusViewModel(
    Guid UserId,
    bool TicketsConfigured,
    int HumansTicketCount,
    Guid? EventSettingsId,
    ParticipationStatus? ParticipationStatus,
    bool SellsInHumans = false)
{
    public bool HasTicket => HumansTicketCount > 0;
}
