using Humans.Tickets.Services;

namespace Humans.Tickets.Models;

internal sealed class TicketDashboardPageBuilder(ITicketManagement ticketQueryService)
{
    public async Task<TicketDashboardViewModel> BuildAsync(CancellationToken ct = default)
    {
        var stats = await ticketQueryService.GetDashboardStatsAsync(ct);

        return new TicketDashboardViewModel
        {
            Stats = stats,
            Currency = stats.RecentOrders.FirstOrDefault()?.Currency ?? "EUR",
        };
    }
}
