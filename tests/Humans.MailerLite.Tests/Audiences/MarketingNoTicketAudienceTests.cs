using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.MailerLite.Tests.Infrastructure;
using Humans.MailerLite.Services.Audiences;
using NodaTime;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.MailerLite.Tests.Audiences;

public class MarketingNoTicketAudienceTests
{
    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_TicketHolder_IsExcluded()
    {
        var optInNoTicket = Guid.NewGuid();   // OptedOut=false, no ticket   → IN
        var optInWithTicket = Guid.NewGuid(); // OptedOut=false, has ticket  → OUT
        var optedOut = Guid.NewGuid();        // OptedOut=true               → OUT
        var noPrefRow = Guid.NewGuid();       // no row                      → OUT

        var audience = NewAudience(
            users: [User(optInNoTicket), User(optInWithTicket), User(optedOut), User(noPrefRow)],
            ticketHolders: [optInWithTicket],
            (optInNoTicket, false), (optInWithTicket, false), (optedOut, true));

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEquivalentTo([optInNoTicket]);
    }

    [HumansFact]
    public async Task ComputeMemberUserIdsAsync_NoUsers_ReturnsEmpty()
    {
        var audience = NewAudience([], []);

        var members = await audience.ComputeMemberUserIdsAsync(CancellationToken.None);

        members.Should().BeEmpty();
    }

    [HumansFact]
    public void Metadata_UsesHumansPrefix()
    {
        var audience = NewAudience([], []);
        audience.Key.Should().Be("marketing-no-ticket");
        audience.MailerLiteGroupName.Should().Be("Humans - Marketing no Ticket");
    }

    private static MarketingNoTicketAudience NewAudience(
        IReadOnlyList<UserInfo> users,
        HashSet<Guid> ticketHolders,
        params (Guid UserId, bool OptedOut)[] marketing)
    {
        var userService = Substitute.For<IUserService>();
        userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());
        userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(users);

        var ticketService = Substitute.For<ITicketService>();
        ticketService.GetTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(OrdersForTicketHolders(ticketHolders));

        return new MarketingNoTicketAudience(userService, ticketService, MarketingPreferenceStubs.For(marketing));
    }

    private static IReadOnlyList<TicketOrderInfo> OrdersForTicketHolders(IEnumerable<Guid> userIds) =>
        userIds.Select(userId => new TicketOrderInfo(
            Id: Guid.NewGuid(),
            BuyerEmail: null,
            TotalAmount: 0m,
            PaymentStatus: TicketPaymentStatus.Paid,
            VendorEventId: "ev_test",
            PurchasedAt: Instant.FromUtc(2026, 1, 1, 0, 0),
            MatchedUserId: null,
            IsCurrentEvent: true,
            Attendees: [new TicketAttendeeInfo(
                Id: Guid.NewGuid(),
                AttendeeName: null,
                AttendeeEmail: null,
                TicketTypeName: null,
                Status: TicketAttendeeStatus.Valid,
                MatchedUserId: userId)])).ToList();

    private static UserInfo User(Guid userId) =>
        UserFixtures.MakeUserInfo(userId);
}
