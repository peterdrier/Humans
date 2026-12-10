using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Domain.Checkout;
using Humans.Tickets.Services;
using NodaTime;
using Xunit;

namespace Humans.Tickets.Tests.Services;

public sealed class CheckoutOrderProjectionTests
{
    private static readonly Guid EventId = Guid.NewGuid();
    private static readonly Instant PaidAt = Instant.FromUtc(2027, 1, 2, 9, 0);

    [HumansTheory]
    [InlineData("Paid", true)]
    [InlineData("Processing", true)]
    [InlineData("Created", false)]
    [InlineData("Pending", false)]
    [InlineData("Failed", false)]
    [InlineData("Expired", false)]
    [InlineData("Cancelled", false)]
    public void Counts_State_OnlyMoneyStates(string state, bool counts) =>
        CheckoutOrderProjection.Counts(Order(state: Enum.Parse<TicketCheckoutOrderState>(state))).Should().Be(counts);

    [HumansTheory]
    [InlineData("Paid", 0L, 0L, TicketPaymentStatus.Paid, 245)]
    [InlineData("Paid", 5000L, 0L, TicketPaymentStatus.Paid, 195)]
    [InlineData("Paid", 22500L, 0L, TicketPaymentStatus.Paid, 20)]
    [InlineData("Paid", 22500L, 2000L, TicketPaymentStatus.Refunded, 0)]
    [InlineData("Paid", 0L, 30000L, TicketPaymentStatus.Refunded, 0)]
    [InlineData("Processing", 0L, 0L, TicketPaymentStatus.Pending, 245)]
    public void ToOrderInfo_Money_NetOfWhatWentBack(
        string state, long refunded, long chargedBack, TicketPaymentStatus status, int total)
    {
        var order = Order(state: Enum.Parse<TicketCheckoutOrderState>(state), refunded: refunded, chargedBack: chargedBack);

        var info = CheckoutOrderProjection.ToOrderInfo(order, [], EventId, EventId);

        info.PaymentStatus.Should().Be(status);
        info.TotalAmount.Should().Be(total);
    }

    [HumansFact]
    public void ToOrderInfo_FreeOrder_StaysPaid()
    {
        var order = Order(ticketMinor: 0, donationMinor: 0);

        CheckoutOrderProjection.ToOrderInfo(order, [], EventId, null).PaymentStatus.Should().Be(TicketPaymentStatus.Paid);
    }

    [HumansFact]
    public void ToOrderInfo_Order_NamesSettingsEvent()
    {
        var order = Order(fee: 180);

        var info = CheckoutOrderProjection.ToOrderInfo(order, [], EventId, EventId);

        info.Should().BeEquivalentTo(new
        {
            order.Id,
            BuyerEmail = "ana@example.com",
            VendorEventId = EventId.ToString(),
            PurchasedAt = PaidAt,
            MatchedUserId = order.BuyerUserId,
            IsCurrentEvent = true,
            StripeFee = 1.80m,
            ApplicationFee = (decimal?)null,
            FeeTax = (decimal?)null,
            IsCheckout = true,
        });
        info.IsForEvent(EventId.ToString(), paidOnly: true).Should().BeTrue();
        info.IsForEvent(null, paidOnly: true).Should().BeTrue();
        info.IsForEvent("ev_2026").Should().BeFalse();
    }

    [HumansFact]
    public void ToOrderInfo_OtherEvent_NotCurrent() =>
        CheckoutOrderProjection.ToOrderInfo(Order(), [], EventId, Guid.NewGuid()).IsCurrentEvent.Should().BeFalse();

    [HumansTheory]
    [InlineData("Valid", TicketAttendeeStatus.Valid)]
    [InlineData("Offered", TicketAttendeeStatus.Valid)]
    [InlineData("Resold", TicketAttendeeStatus.Void)]
    [InlineData("Void", TicketAttendeeStatus.Void)]
    public void ToAttendee_State_HeldReadsValid(string state, TicketAttendeeStatus status)
    {
        var ticket = Ticket(Enum.Parse<TicketCheckoutTicketState>(state));

        var attendee = CheckoutOrderProjection.ToAttendee(ticket);

        attendee.Should().BeEquivalentTo(new
        {
            ticket.Id,
            AttendeeName = "Ana Holder",
            AttendeeEmail = "ana@example.com",
            TicketTypeName = "Wave 1",
            Status = status,
            MatchedUserId = ticket.HolderUserId,
            Barcode = "HUM-1",
            CheckedInAt = (Instant?)null,
        });
    }

    [HumansFact]
    public void ToAttendee_Child_LabelNamesKind()
    {
        var child = new TicketCheckoutTicket { Kind = TicketHolderKind.Child, WaveName = "Under 12", Barcode = "C" };

        CheckoutOrderProjection.ToAttendee(child).TicketTypeName.Should().Be("Child · Under 12");
    }

    [HumansFact]
    public void SalesRow_Untouched_AllPaid()
    {
        var row = CheckoutOrderProjection.SalesRow(Order(fee: 400), [Ticket(), Ticket(TicketCheckoutTicketState.Resold)]);

        row.Refunded.Should().BeNull();
        row.Paid.Should().BeEquivalentTo(new
        {
            PurchasedAt = PaidAt,
            TotalAmount = 245m,
            DonationAmount = 20m,
            VatAmount = 20.45m,
            AttendeeCount = 1,
            VipDonations = 0m,
            LiveSeatGross = 225m,
            DiscountAmount = 0m,
            StripeFee = 4m,
        });
    }

    [HumansFact]
    public void SalesRow_PartialRefund_SplitsWithoutDoubleFees()
    {
        var row = CheckoutOrderProjection.SalesRow(Order(refunded: 11250, fee: 400), [Ticket()]);

        row.Paid!.TotalAmount.Should().Be(132.50m);
        row.Paid.LiveSeatGross.Should().Be(112.50m);
        row.Paid.VatAmount.Should().Be(10.23m);
        row.Paid.DonationAmount.Should().Be(20m);
        row.Paid.StripeFee.Should().Be(4m);
        row.Refunded!.TotalAmount.Should().Be(112.50m);
        row.Refunded.StripeFee.Should().BeNull();
        (row.Paid.TotalAmount + row.Refunded.TotalAmount).Should().Be(245m);
    }

    [HumansFact]
    public void SalesRow_ChargebackPastTickets_ReachesDonations()
    {
        var row = CheckoutOrderProjection.SalesRow(Order(chargedBack: 23500), [Ticket()]);

        row.Paid!.TotalAmount.Should().Be(10m);
        row.Paid.LiveSeatGross.Should().Be(0m);
        row.Paid.VatAmount.Should().Be(0m);
        row.Paid.DonationAmount.Should().Be(10m);
        row.Refunded!.TotalAmount.Should().Be(235m);
    }

    [HumansFact]
    public void SalesRow_AllReturned_OnlyRefundedWithFee()
    {
        var row = CheckoutOrderProjection.SalesRow(Order(refunded: 22500, chargedBack: 2000, fee: 400), [Ticket()]);

        row.Paid.Should().BeNull();
        row.Refunded!.TotalAmount.Should().Be(245m);
        row.Refunded.StripeFee.Should().Be(4m);
    }

    [HumansFact]
    public void SalesRows_UnpaidOrders_AreSkipped()
    {
        var paid = Order();
        var processing = Order(state: TicketCheckoutOrderState.Processing);
        var tickets = new[] { Ticket() }.ToLookup(_ => paid.Id);
        var sale = new CheckoutSale(new TicketingSettings { EventSettingsId = EventId }, [paid, processing], tickets);

        var rows = CheckoutOrderProjection.SalesRows([sale]);

        rows.Should().ContainSingle().Which.Order.Should().BeSameAs(paid);
        rows[0].Tickets.Should().ContainSingle();
    }

    private static TicketCheckoutOrder Order(
        TicketCheckoutOrderState state = TicketCheckoutOrderState.Paid,
        long ticketMinor = 22500, long donationMinor = 2000,
        long refunded = 0, long chargedBack = 0, long? fee = null) => new()
        {
            Id = Guid.NewGuid(),
            BuyerUserId = Guid.NewGuid(),
            BuyerName = "Ana Buyer",
            BuyerEmail = "ana@example.com",
            State = state,
            TotalMinor = ticketMinor + donationMinor,
            RefundedMinor = refunded,
            ChargedBackMinor = chargedBack,
            FeeMinor = fee,
            CreatedAt = PaidAt - Duration.FromMinutes(5),
            PaidAt = state == TicketCheckoutOrderState.Paid ? PaidAt : null,
            Lines =
            [
                new TicketCheckoutOrderLine { Kind = OrderLineKind.Ticket, AmountMinor = ticketMinor, VatRate = 0.10m },
                new TicketCheckoutOrderLine { Kind = OrderLineKind.Donation, AmountMinor = donationMinor },
            ],
        };

    private static TicketCheckoutTicket Ticket(TicketCheckoutTicketState state = TicketCheckoutTicketState.Valid) => new()
    {
        Id = Guid.NewGuid(),
        HolderUserId = Guid.NewGuid(),
        HolderName = "Ana Holder",
        HolderEmail = "ana@example.com",
        Barcode = "HUM-1",
        WaveName = "Wave 1",
        PricePaidMinor = 22500,
        State = state,
    };
}
