using Humans.Tickets.Contracts;
using Humans.Tickets.Services;
using Microsoft.Extensions.Options;

namespace Humans.Tickets.Models;

internal sealed class TicketDashboardPageBuilder(
    ITicketVendorService vendorService,
    IOptions<TicketVendorSettings> settings,
    ITicketManagement ticketQueryService,
    ILogger<TicketDashboardPageBuilder> logger)
{
    private readonly TicketVendorSettings _settings = settings.Value;

    public async Task<TicketDashboardViewModel> BuildAsync(bool canAccessFinance, CancellationToken ct = default)
    {
        if (!_settings.IsConfigured)
            return new TicketDashboardViewModel { IsConfigured = false };

        var stats = await ticketQueryService.GetDashboardStatsAsync(ct);
        var currency = stats.RecentOrders.FirstOrDefault()?.Currency ?? "EUR";
        var breakEven = await ticketQueryService.CalculateBreakEvenAsync(
            stats.TicketsSold,
            stats.Revenue,
            currency,
            canAccessFinance,
            _settings.BreakEvenTarget, ct);
        var totalCapacity = await LoadTotalCapacityAsync(ct);

        return new TicketDashboardViewModel
        {
            Stats = stats,
            TotalCapacity = totalCapacity,
            BreakEvenDetail = breakEven.Detail,
            BreakEvenTarget = breakEven.Target,
            Currency = currency,
            TicketsRemaining = totalCapacity - stats.TicketsSold,
            IsConfigured = true,
        };
    }

    private async Task<int> LoadTotalCapacityAsync(CancellationToken ct)
    {
        try
        {
            var summary = await vendorService.GetEventSummaryAsync(_settings.EventId, ct);
            return summary?.TotalCapacity ?? 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not fetch event summary from vendor");
            return 0;
        }
    }
}
