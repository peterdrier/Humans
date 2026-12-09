using Humans.Base.Extensions;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Humans.Tickets.ViewComponents;

/// <summary>
/// A failed holdings read says the status is unavailable, never "no ticket" with buy/declare actions. Renders
/// nothing off season unless a sale is open in Humans.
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
        var configured = ticketSettings.Value.IsConfigured;
        var ticketCount = configured ? await TicketCountAsync(userId) : 0;
        if (ticketCount is null)
        {
            return View(new MemberTicketStatusViewModel(userId, configured, 0, null, null, HoldingsUnavailable: true)
            {
                SellsInHumans = sellsInHumans,
                HumansTicketCount = humansTickets,
            });
        }
        var eventSettingsId = activeEvent?.Id;

        return View(new MemberTicketStatusViewModel(
            userId,
            configured,
            ticketCount.Value,
            eventSettingsId,
            eventSettingsId is null ? null : await ParticipationStatusAsync(userId, eventSettingsId.Value))
        {
            SellsInHumans = sellsInHumans,
            HumansTicketCount = humansTickets,
        });
    }

    /// <summary>Null when the holdings read failed.</summary>
    private async Task<int?> TicketCountAsync(Guid userId)
    {
        try
        {
            return (await ticketService.GetUserTicketHoldingsAsync(userId)).TicketCount;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load ticket status for user {UserId}", userId);
            return null;
        }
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
    int UserTicketCount,
    Guid? EventSettingsId,
    ParticipationStatus? ParticipationStatus,
    bool HoldingsUnavailable = false,
    bool SellsInHumans = false)
{
    public const string TicketPurchaseUrl = "https://tickets.nobodies.team";

    /// <summary>Held tickets (Valid or Offered) bought through Humans, for the active event and any open sale; <see cref="UserTicketCount"/> counts the vendor sync's.</summary>
    public int HumansTicketCount { get; init; }

    public bool HasTicket => UserTicketCount + HumansTicketCount > 0;
}
