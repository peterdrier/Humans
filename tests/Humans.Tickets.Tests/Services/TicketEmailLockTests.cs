using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services;
using NodaTime;
using NSubstitute;

namespace Humans.Tickets.Tests.Services;

public sealed class TicketEmailLockTests
{
    [HumansFact]
    public async Task EmailLock_UnmatchedAddresses_AreNotLocked()
    {
        var userId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var tickets = Substitute.For<ITicketService>();
        tickets.GetTicketOrdersAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TicketOrderInfo>>(
        [
            Order(userId, "buyer@example.com", Attendee(userId, "attendee@example.com"), Attendee(otherId, "friend@example.com")),
            Order(otherId, "other-buyer@example.com", Attendee(userId, "second@example.com")),
        ]));

        var locked = await new TicketEmailLock(tickets).GetLockedAddressesAsync(userId);

        locked.Should().BeEquivalentTo(["buyer@example.com", "attendee@example.com", "second@example.com"]);
    }

    [HumansFact]
    public async Task EmailLock_CheckoutOrders_LockNothing()
    {
        var userId = Guid.NewGuid();
        var tickets = Substitute.For<ITicketService>();
        tickets.GetTicketOrdersAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TicketOrderInfo>>(
        [
            Order(userId, "buyer@example.com", Attendee(userId, "holder@example.com")) with { IsCheckout = true },
        ]));

        var locked = await new TicketEmailLock(tickets).GetLockedAddressesAsync(userId);

        locked.Should().BeEmpty();
    }

    private static TicketOrderInfo Order(Guid buyerId, string buyerEmail, params TicketAttendeeInfo[] attendees) => new(
        Guid.NewGuid(), buyerEmail, 100m, TicketPaymentStatus.Paid, "event",
        Instant.MinValue, buyerId, true, attendees);

    private static TicketAttendeeInfo Attendee(Guid userId, string email) => new(
        Guid.NewGuid(), "Attendee", email, "Full Week", TicketAttendeeStatus.Valid, userId);
}
