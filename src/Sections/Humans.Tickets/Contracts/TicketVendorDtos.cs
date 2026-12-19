using NodaTime;

namespace Humans.Tickets.Contracts;

public record VendorEventSummaryDto(
    string EventName,
    int TotalCapacity,
    int TicketsSold,
    int TicketsRemaining);

public record DiscountCodeSpec(
    int Count,
    DiscountType DiscountType,
    decimal DiscountValue,
    Instant? ExpiresAt);

public enum DiscountType
{
    Percentage,
    Fixed,
}
