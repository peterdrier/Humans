using System.Globalization;
using Humans.Tickets.Contracts;

namespace Humans.TicketTailor.Services;

/// <summary>Non-production stand-in for the event summary and discount-code operations.</summary>
internal sealed class StubTicketVendorService : ITicketVendorService
{
    public Task<VendorEventSummaryDto> GetEventSummaryAsync(
        string eventId, CancellationToken ct = default)
    {
        const int capacity = 2000;
        const int sold = 600;

        return Task.FromResult(new VendorEventSummaryDto(
            EventName: "Demo Event (Stub)",
            TotalCapacity: capacity,
            TicketsSold: sold,
            TicketsRemaining: capacity - sold));
    }

    public Task<IReadOnlyList<string>> GenerateDiscountCodesAsync(
        DiscountCodeSpec spec, CancellationToken ct = default)
    {
        var prefix = spec.DiscountType == DiscountType.Percentage ? "PCT" : "FIX";
        IReadOnlyList<string> codes = Enumerable.Range(1, spec.Count)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"DEMO-{prefix}-{i:0000}"))
            .ToList();
        return Task.FromResult(codes);
    }
}
