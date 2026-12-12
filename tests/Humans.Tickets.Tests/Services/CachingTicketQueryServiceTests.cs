using Xunit;
using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Humans.Tickets.Services;
using Humans.Tickets.Services.Dtos;

namespace Humans.Tickets.Tests.Services;

public sealed class CachingTicketQueryServiceTests
{
    private static readonly Guid UserA = Guid.NewGuid();
    private static readonly Guid UserB = Guid.NewGuid();
    private static readonly Guid UserC = Guid.NewGuid();

    private readonly ITicketManagement _inner;
    private readonly ITicketSyncService _sync = Substitute.For<ITicketSyncService>();
    private readonly IAttendeeContactImportService _import = Substitute.For<IAttendeeContactImportService>();
    private readonly FakeClock _clock;
    private readonly CachingTicketQueryService _decorator;

    public CachingTicketQueryServiceTests()
    {
        _inner = Substitute.For<ITicketManagement>();

        var services = new ServiceCollection();
        services.AddKeyedScoped<ITicketManagement>(
            CachingTicketQueryService.InnerServiceKey,
            (_, _) => _inner);
        services.AddKeyedScoped<ITicketSyncService>(CachingTicketQueryService.InnerServiceKey, (_, _) => _sync);
        services.AddKeyedScoped<IAttendeeContactImportService>(CachingTicketQueryService.InnerServiceKey, (_, _) => _import);
        var scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _clock = new FakeClock(Instant.FromUtc(2026, 5, 1, 0, 0));

        _decorator = new CachingTicketQueryService(
            scopeFactory,
            _clock,
            NullLogger<CachingTicketQueryService>.Instance);

        SeedOrders();
        SeedCheckout();
        _inner.GetUserTicketHoldingsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new UserTicketHoldings(0, [])));
    }

    [HumansTheory]
    [InlineData("BC-Exact", true)]
    [InlineData(" BC-Exact ", true)]
    [InlineData("bc-exact", false)]
    [InlineData("old-event", false)]
    [InlineData("unknown", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public async Task BarcodeLookup_Code_MatchesExactly(string? barcode, bool found)
    {
        var hit = MakeAttendee(UserA, TicketAttendeeStatus.Void) with { Barcode = "BC-Exact" };
        var past = MakeOrder(Guid.NewGuid(), null,
            MakeAttendee(UserB, TicketAttendeeStatus.Valid) with { Barcode = "old-event" })
            with
        { IsCurrentEvent = false };
        SeedOrders(past);
        SeedCheckout(MakeOrder(Guid.NewGuid(), null, hit) with { IsCheckout = true });

        var result = await _decorator.FindCurrentEventAttendeeByBarcodeAsync(
            barcode);

        if (found) result.Should().BeSameAs(hit);
        else result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetTicketOrdersAsync_ProjectionDerivesCurrentTicketHolders()
    {
        SeedCheckout(MakeOrder(Guid.NewGuid(), matchedUserId: null, attendees: [
            MakeAttendee(matchedUserId: UserA, status: TicketAttendeeStatus.Valid),
            MakeAttendee(matchedUserId: UserB, status: TicketAttendeeStatus.CheckedIn),
            MakeAttendee(matchedUserId: UserC, status: TicketAttendeeStatus.Void),
        ]));

        var result = (await _decorator.GetTicketOrdersAsync())
            .Where(o => o.IsCurrentEvent)
            .SelectMany(o => o.Attendees)
            .Where(a => a.MatchedUserId.HasValue
                && a.Status is TicketAttendeeStatus.Valid or TicketAttendeeStatus.CheckedIn)
            .Select(a => a.MatchedUserId!.Value)
            .ToHashSet();

        result.Should().BeEquivalentTo([UserA, UserB]);
    }

    [HumansFact]
    public async Task GetTicketOrdersAsync_CachesInnerProjection()
    {
        SeedOrders(
            MakeOrder(Guid.NewGuid(), matchedUserId: UserA, attendees: []),
            MakeOrder(Guid.NewGuid(), matchedUserId: null, attendees: [
                MakeAttendee(matchedUserId: UserB, status: TicketAttendeeStatus.Valid),
            ]));

        var first = await _decorator.GetTicketOrdersAsync();
        var second = await _decorator.GetTicketOrdersAsync();

        first.Should().BeEquivalentTo(second);
        await _inner.Received(1).GetVendorTicketOrdersAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetTicketOrdersAsync_CheckoutOrders_ReadLiveEachTime()
    {
        SeedOrders(MakeOrder(Guid.NewGuid(), matchedUserId: UserA));
        var first = MakeOrder(Guid.NewGuid(), matchedUserId: UserB) with { IsCheckout = true };
        var second = first with { PaymentStatus = TicketPaymentStatus.Refunded, TotalAmount = 0m };

        SeedCheckout(first);
        var before = await _decorator.GetTicketOrdersAsync();
        SeedCheckout(second);
        var after = await _decorator.GetTicketOrdersAsync();

        before.Should().ContainSingle(o => o.IsCheckout).Which.Should().Be(first);
        after.Should().ContainSingle(o => o.IsCheckout).Which.Should().Be(second);
        await _inner.Received(1).GetVendorTicketOrdersAsync(Arg.Any<CancellationToken>());
        await _inner.Received(2).GetCheckoutTicketOrdersAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetTicketOrdersAsync_ActiveEventInHumans_VendorNotCurrent()
    {
        SeedOrders(MakeOrder(Guid.NewGuid(), matchedUserId: UserA));
        SeedCheckout(activeEventSellsInHumans: true);

        var orders = await _decorator.GetTicketOrdersAsync();

        orders.Should().ContainSingle().Which.IsCurrentEvent.Should().BeFalse();
    }

    [HumansFact]
    public async Task BarcodeLookup_CheckoutTicket_Found()
    {
        var ticket = MakeAttendee(UserA, TicketAttendeeStatus.Valid) with { Barcode = "HUM-1" };
        SeedCheckout(MakeOrder(Guid.NewGuid(), UserA, ticket) with { IsCheckout = true });

        var hit = await _decorator.FindCurrentEventAttendeeByBarcodeAsync("HUM-1");

        hit.Should().BeSameAs(ticket);
    }

    [HumansFact]
    public async Task GetUserTicketHoldingsAsync_UsesTrackedUserCache()
    {
        SeedHoldings(UserA, new UserTicketHoldings(1, [], TicketCount: 1));

        var first = await _decorator.GetUserTicketHoldingsAsync(UserA);
        var second = await _decorator.GetUserTicketHoldingsAsync(UserA);

        first.TicketCount.Should().Be(1);
        second.TicketCount.Should().Be(1);
        await _inner.Received(1).GetUserTicketHoldingsAsync(UserA, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetUserTicketHoldingsAsync_ReloadsExpiredTrackedEntry()
    {
        var stale = new UserTicketHoldings(1, [], TicketCount: 1);
        var fresh = new UserTicketHoldings(1, [], TicketCount: 2);
        _inner.GetUserTicketHoldingsAsync(UserA, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(stale), Task.FromResult(fresh));

        var first = await _decorator.GetUserTicketHoldingsAsync(UserA);
        _clock.Advance(Duration.FromMinutes(6));
        var second = await _decorator.GetUserTicketHoldingsAsync(UserA);

        first.TicketCount.Should().Be(1);
        second.TicketCount.Should().Be(2);
        await _inner.Received(2).GetUserTicketHoldingsAsync(UserA, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetUserTicketHoldingsAsync_LoadBeforeEviction_SkipsCache(
        bool expired)
    {
        var old = new UserTicketHoldings(1, [], TicketCount: 1);
        var current = new UserTicketHoldings(0, []);
        var pending = new TaskCompletionSource<UserTicketHoldings>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (expired)
        {
            SeedHoldings(UserA, old);
            await _decorator.GetUserTicketHoldingsAsync(UserA);
            _clock.Advance(Duration.FromMinutes(6));
        }
        _inner.GetUserTicketHoldingsAsync(UserA).Returns(pending.Task, Task.FromResult(current));
        var read = _decorator.GetUserTicketHoldingsAsync(UserA);

        await _decorator.EraseForUserAsync(UserA, CancellationToken.None);
        pending.SetResult(old);
        (await read).Should().BeSameAs(old);

        (await _decorator.GetUserTicketHoldingsAsync(UserA)).Should().BeSameAs(current);
    }

    [HumansFact]
    public async Task Sync_RetiredAdapter_PreservesSnapshot()
    {
        await PrimeAsync(UserA, UserB);
        _sync.ClearReceivedCalls();

        (await _decorator.SyncAsync()).Should().Be(new TicketSyncResult(0, 0, 0, 0, 0));
        await _decorator.ResetSyncStateForFullResyncAsync();
        await _decorator.SetScheduledSyncEnabledAsync(true);
        (await _decorator.IsScheduledSyncEnabledAsync()).Should().BeFalse();

        _sync.ReceivedCalls().Should().BeEmpty();
        await AssertReloadedAsync(orders: false, reloaded: [], kept: [UserA, UserB]);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetTicketOrders_RetiredMirror_StaysHistorical(bool activeCheckout)
    {
        var vendor = MakeOrder(Guid.NewGuid(), UserA,
            MakeAttendee(UserA, TicketAttendeeStatus.Valid) with { Barcode = "historic" });
        SeedOrders(vendor);
        SeedCheckout(activeEventSellsInHumans: activeCheckout);
        await _decorator.GetTicketOrdersAsync();
        SeedOrders(); // The second read must use the warm snapshot.

        var orders = await _decorator.GetTicketOrdersAsync();

        orders.Should().ContainSingle().Which.Should().BeEquivalentTo(vendor with { IsCurrentEvent = false });
        (await _decorator.FindCurrentEventAttendeeByBarcodeAsync("historic")).Should().BeNull();
        await _inner.Received(1).GetVendorTicketOrdersAsync(Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyContactImport_ParticipationThrows_StillDropsCaches(bool throws)
    {
        await PrimeAsync(UserA, UserB);
        var plan = new AttendeeImportPlan([], 0);
        if (throws)
        {
            _import.ApplyAsync(plan, Arg.Any<IReadOnlySet<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<AttendeeImportResult>(new InvalidOperationException("participation failed")));
        }

        var apply = () => _decorator.ApplyAsync(plan, new HashSet<Guid>());
        if (throws) await apply.Should().ThrowAsync<InvalidOperationException>();
        else await apply();

        await AssertReloadedAsync(orders: true, reloaded: [UserA, UserB], kept: []);
    }

    [HumansFact]
    public async Task EraseForUserAsync_Erased_DropsCaches()
    {
        await PrimeAsync(UserA, UserB);

        await _decorator.EraseForUserAsync(UserA, CancellationToken.None);

        await _inner.Received(1).EraseForUserAsync(UserA, Arg.Any<CancellationToken>());
        await AssertReloadedAsync(orders: true, reloaded: [UserA, UserB], kept: []);
    }

    [HumansFact]
    public async Task ReassignAsync_Merged_KeepsOtherUsersCached()
    {
        var now = Instant.FromUtc(2026, 5, 16, 12, 0);
        await PrimeAsync(UserA, UserB, UserC);

        await _decorator.ReassignAsync(UserA, UserB, UserC, now, CancellationToken.None);

        await _sync.Received(1).ReassignAsync(UserA, UserB, UserC, now, Arg.Any<CancellationToken>());
        await AssertReloadedAsync(orders: true, reloaded: [UserA, UserB], kept: [UserC]);
    }

    [HumansFact]
    public async Task SetPostEventHoldDays_DropsAllHoldings_KeepsProjection()
    {
        await PrimeAsync(UserA, UserB);

        await _decorator.SetPostEventHoldDaysAsync(60);

        await _sync.Received(1).SetPostEventHoldDaysAsync(60, Arg.Any<CancellationToken>());
        await AssertReloadedAsync(orders: false, reloaded: [UserA, UserB], kept: []);
    }

    [HumansFact]
    public async Task ReadPassThroughs_KeepBothSlicesCached()
    {
        await PrimeAsync(UserA);

        await _decorator.ResetSyncStateForFullResyncAsync();
        await _decorator.BuildPlanAsync();
        await _decorator.ContributeForUserAsync(UserA, CancellationToken.None);

        await AssertReloadedAsync(orders: false, reloaded: [], kept: [UserA]);
    }

    /// <summary>Loads the order projection and each user's holdings, then forgets those calls.</summary>
    private async Task PrimeAsync(params Guid[] users)
    {
        SeedOrders(users.Select(u => MakeOrder(Guid.NewGuid(), matchedUserId: u, attendees: [
            MakeAttendee(matchedUserId: u, status: TicketAttendeeStatus.Valid),
        ])).ToArray());
        foreach (var user in users)
            SeedHoldings(user, new UserTicketHoldings(1, [], TicketCount: 1));

        _ = await _decorator.GetTicketOrdersAsync();
        foreach (var user in users)
            _ = await _decorator.GetUserTicketHoldingsAsync(user);
        _inner.ClearReceivedCalls();
    }

    /// <summary>Reads everything again and checks which reads reached the inner service.</summary>
    private async Task AssertReloadedAsync(bool orders, Guid[] reloaded, Guid[] kept)
    {
        _ = await _decorator.GetTicketOrdersAsync();
        foreach (var user in reloaded.Concat(kept))
            _ = await _decorator.GetUserTicketHoldingsAsync(user);

        await _inner.Received(orders ? 1 : 0).GetVendorTicketOrdersAsync(Arg.Any<CancellationToken>());
        foreach (var user in reloaded)
            await _inner.Received(1).GetUserTicketHoldingsAsync(user, Arg.Any<CancellationToken>());
        foreach (var user in kept)
            await _inner.DidNotReceive().GetUserTicketHoldingsAsync(user, Arg.Any<CancellationToken>());
    }

    private void SeedOrders(params TicketOrderInfo[] orders)
    {
        _inner.GetVendorTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TicketOrderInfo>>(orders));
    }

    private void SeedCheckout(params TicketOrderInfo[] orders) => SeedCheckout(false, orders);

    private void SeedCheckout(bool activeEventSellsInHumans, params TicketOrderInfo[] orders) =>
        _inner.GetCheckoutTicketOrdersAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new CheckoutTicketOrders(orders, activeEventSellsInHumans)));

    private void SeedHoldings(Guid userId, UserTicketHoldings holdings) =>
        _inner.GetUserTicketHoldingsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(holdings));

    private static TicketOrderInfo MakeOrder(
        Guid id, Guid? matchedUserId, params TicketAttendeeInfo[] attendees) => new(
            Id: id,
            BuyerEmail: "buyer@example.com",
            TotalAmount: 100m,
            PaymentStatus: TicketPaymentStatus.Paid,
            VendorEventId: "ev_test",
            PurchasedAt: Instant.FromUtc(2026, 5, 1, 0, 0),
            MatchedUserId: matchedUserId,
            IsCurrentEvent: true,
            Attendees: attendees.ToList());

    private static TicketAttendeeInfo MakeAttendee(
        Guid? matchedUserId,
        TicketAttendeeStatus status,
        string? email = null) => new(
            Id: Guid.NewGuid(),
            AttendeeName: "Attendee",
            AttendeeEmail: email,
            TicketTypeName: "Full Week",
            Status: status,
            MatchedUserId: matchedUserId);
}
