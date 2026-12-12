using Humans.Tickets.Contracts;
using Humans.Tickets.Services;
using Microsoft.Extensions.Options;

namespace Humans.Tickets.Models;

internal sealed class TicketDashboardPageBuilder(
    IOptions<TicketVendorSettings> settings,
    ITicketManagement ticketQueryService)
{
    private readonly TicketVendorSettings _settings = settings.Value;

    public async Task<TicketDashboardViewModel> BuildAsync(bool canAccessFinance, CancellationToken ct = default)
    {
        var stats = await ticketQueryService.GetDashboardStatsAsync(ct);
        var currency = stats.RecentOrders.FirstOrDefault()?.Currency ?? "EUR";
        var breakEven = await ticketQueryService.CalculateBreakEvenAsync(
            stats.TicketsSold,
            stats.Revenue,
            currency,
            canAccessFinance,
            _settings.BreakEvenTarget, ct);
        const int totalCapacity = 0;

        return new TicketDashboardViewModel
        {
            Stats = stats,
            TotalCapacity = totalCapacity,
            BreakEvenDetail = breakEven.Detail,
            BreakEvenTarget = breakEven.Target,
            Currency = currency,
            TicketsRemaining = 0,
            IsConfigured = true,
        };
    }

}
