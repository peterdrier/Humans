using NodaTime;

namespace Humans.Tickets.Contracts;

public record VendorOrderDto(
    string VendorOrderId,
    string BuyerName,
    string BuyerEmail,
    decimal TotalAmount,
    string Currency,
    string? DiscountCode,
    string PaymentStatus,
    string? VendorDashboardUrl,
    Instant PurchasedAt,
    string? StripePaymentIntentId = null,
    decimal? DiscountAmount = null,
    decimal DonationAmount = 0m);

public record VendorTicketDto(
    string VendorTicketId,
    string? VendorOrderId,
    string AttendeeName,
    string? AttendeeEmail,
    string TicketTypeName,
    decimal Price,
    string Status,
    string? Barcode = null);

/// <summary>Separate from the ticket's status, which stays valid once scanned.</summary>
public record VendorCheckInDto(string VendorTicketId, Instant CheckedInAt);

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
    Fixed
}
