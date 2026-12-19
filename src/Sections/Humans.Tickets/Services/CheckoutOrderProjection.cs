using Humans.Tickets.Contracts;
using Humans.Tickets.Domain.Checkout;
using Humans.Tickets.Services.Checkout;
using Humans.Tickets.Services.Dtos;
using NodaTime;

namespace Humans.Tickets.Services;

/// <summary>One event's checkout orders that count, with their issued tickets.</summary>
internal sealed record CheckoutSale(
    TicketingSettings Ticketing,
    IReadOnlyList<TicketCheckoutOrder> Orders,
    ILookup<Guid, TicketCheckoutTicket> TicketsByOrder);

/// <summary>A paid checkout order split as the sales reports read Ticket Tailor's: what stayed, and what went back.</summary>
internal sealed record CheckoutSalesRow(
    TicketCheckoutOrder Order,
    IReadOnlyList<TicketCheckoutTicket> Tickets,
    PaidOrderSalesRow? Paid,
    RefundedOrderRow? Refunded);

/// <summary>
/// Humans' checkout orders in the shapes the Ticket Tailor reads use, so every report counts both. Only orders that took
/// money or are taking it count (Paid, and Processing read as Pending), as Ticket Tailor only holds completed orders.
/// Refunds and chargebacks come off the ticket lines first, since Tickets only ever refunds ticket lines.
/// </summary>
internal static class CheckoutOrderProjection
{
    internal static bool Counts(TicketCheckoutOrder order) =>
        order.State is TicketCheckoutOrderState.Paid or TicketCheckoutOrderState.Processing;

    internal static Instant PurchasedAt(TicketCheckoutOrder order) => order.PaidAt ?? order.CreatedAt;

    internal static long ReturnedMinor(TicketCheckoutOrder order) =>
        Math.Min(order.TotalMinor, order.RefundedMinor + order.ChargedBackMinor);

    /// <summary>A paid order stays Paid when refunded; only one with nothing left reads Refunded. A free order stays Paid.</summary>
    internal static TicketPaymentStatus PaymentStatus(TicketCheckoutOrder order) =>
        order.State == TicketCheckoutOrderState.Processing ? TicketPaymentStatus.Pending
        : order.TotalMinor > 0 && ReturnedMinor(order) == order.TotalMinor ? TicketPaymentStatus.Refunded
        : TicketPaymentStatus.Paid;

    internal static TicketOrderInfo ToOrderInfo(
        TicketCheckoutOrder order, IEnumerable<TicketCheckoutTicket> tickets, Guid eventSettingsId, Guid? activeEventId) => new(
        Id: order.Id,
        BuyerEmail: order.BuyerEmail,
        TotalAmount: Euros(order.TotalMinor - ReturnedMinor(order)),
        PaymentStatus: PaymentStatus(order),
        VendorEventId: eventSettingsId.ToString(),
        PurchasedAt: PurchasedAt(order),
        MatchedUserId: order.BuyerUserId,
        IsCurrentEvent: eventSettingsId == activeEventId,
        Attendees: [.. tickets.Select(ToAttendee)],
        StripeFee: order.FeeMinor is { } fee ? Euros(fee) : null,
        IsCheckout: true);

    /// <summary>Gate's scans are the only admission record, so a checkout ticket never reads CheckedIn.</summary>
    internal static TicketAttendeeInfo ToAttendee(TicketCheckoutTicket ticket) => new(
        Id: ticket.Id,
        AttendeeName: ticket.HolderName,
        AttendeeEmail: ticket.HolderEmail,
        TicketTypeName: TicketGateLookup.Label(ticket),
        Status: ticket.IsHeld ? TicketAttendeeStatus.Valid : TicketAttendeeStatus.Void,
        MatchedUserId: ticket.HolderUserId,
        Barcode: ticket.Barcode);

    /// <summary>
    /// Paid orders only. The paid part is the money that stayed (none once everything went back), bucketed with its
    /// held tickets; the refunded part is what went back, with the fee once nothing stayed, since a refund never returns it.
    /// Checkout records no VIP split (the VIP remainder is a donation line), application fee or fee VAT.
    /// </summary>
    internal static IReadOnlyList<CheckoutSalesRow> SalesRows(IEnumerable<CheckoutSale> sales) =>
    [
        .. sales.SelectMany(s => s.Orders
            .Where(o => o.State == TicketCheckoutOrderState.Paid)
            .Select(o => SalesRow(o, [.. s.TicketsByOrder[o.Id]]))),
    ];

    internal static CheckoutSalesRow SalesRow(TicketCheckoutOrder order, IReadOnlyList<TicketCheckoutTicket> tickets)
    {
        var returned = ReturnedMinor(order);
        var ticketTotal = order.TicketTotalMinor;
        var donationTotal = order.Lines.Where(l => l.Kind == OrderLineKind.Donation).Sum(l => l.AmountMinor);
        var ticketNet = Math.Max(0, ticketTotal - returned);
        var donationNet = Math.Max(0, donationTotal - Math.Max(0, returned - ticketTotal));
        var ticketVat = order.Lines.Where(l => l.Kind == OrderLineKind.Ticket)
            .Sum(l => l.AmountMinor * l.VatRate / (1 + l.VatRate));
        var vat = ticketTotal > 0 ? Math.Round(ticketVat * ticketNet / ticketTotal / 100m, 2) : 0m;
        var fee = order.FeeMinor is { } feeMinor ? Euros(feeMinor) : (decimal?)null;
        var allReturned = order.TotalMinor > 0 && returned == order.TotalMinor;
        var purchasedAt = PurchasedAt(order);

        var paid = allReturned ? null : new PaidOrderSalesRow
        {
            PurchasedAt = purchasedAt,
            TotalAmount = Euros(order.TotalMinor - returned),
            DonationAmount = Euros(donationNet),
            VatAmount = vat,
            AttendeeCount = tickets.Count(t => t.IsHeld),
            LiveSeatGross = Euros(ticketNet),
            StripeFee = fee,
        };
        var refunded = returned == 0 ? null : new RefundedOrderRow
        {
            PurchasedAt = purchasedAt,
            TotalAmount = Euros(returned),
            StripeFee = allReturned ? fee : null,
        };
        return new CheckoutSalesRow(order, tickets, paid, refunded);
    }

    private static decimal Euros(long minor) => minor / 100m;
}
