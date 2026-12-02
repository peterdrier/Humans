using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Tickets.Tests.Services;

public sealed class CachingTicketVendorServiceTests
{
    private readonly ITicketVendorService _inner;
    private readonly FakeClock _clock;
    private readonly CachingTicketVendorService _decorator;

    public CachingTicketVendorServiceTests()
    {
        _inner = Substitute.For<ITicketVendorService>();

        var services = new ServiceCollection();
        services.AddKeyedScoped<ITicketVendorService>(
            TicketVendorServiceKeys.InnerServiceKey,
            (_, _) => _inner);
        var scopeFactory = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _clock = new FakeClock(Instant.FromUtc(2026, 5, 1, 0, 0));

        _decorator = new CachingTicketVendorService(
            scopeFactory,
            _clock,
            NullLogger<CachingTicketVendorService>.Instance);
    }

    private static VendorEventSummaryDto MakeSummary(string eventId, int sold = 10) =>
        new(EventName: "Test Event", TotalCapacity: 100, TicketsSold: sold, TicketsRemaining: 100 - sold);

    [HumansFact]
    public async Task GetEventSummaryAsync_Miss_CallsInnerOnce()
    {
        var summary = MakeSummary("ev_test");
        _inner.GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>()).Returns(Task.FromResult(summary));

        var result = await _decorator.GetEventSummaryAsync("ev_test");

        result.Should().Be(summary);
        await _inner.Received(1).GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetEventSummaryAsync_Hit_DoesNotCallInnerAgain()
    {
        _inner.GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSummary("ev_test")));

        var first = await _decorator.GetEventSummaryAsync("ev_test");
        var second = await _decorator.GetEventSummaryAsync("ev_test");

        second.Should().Be(first);
        await _inner.Received(1).GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetOrdersAsync_EvictsThatEventsSummaryOnly()
    {
        _inner.GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSummary("ev_test", sold: 1)), Task.FromResult(MakeSummary("ev_test", sold: 2)));
        _inner.GetEventSummaryAsync("ev_other", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSummary("ev_other")));
        _inner.GetOrdersAsync(null, "ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VendorOrderDto>>([]));

        var first = await _decorator.GetEventSummaryAsync("ev_test");
        await _decorator.GetEventSummaryAsync("ev_other");
        await _decorator.GetOrdersAsync(null, "ev_test");
        var second = await _decorator.GetEventSummaryAsync("ev_test");
        await _decorator.GetEventSummaryAsync("ev_other");

        first.TicketsSold.Should().Be(1);
        second.TicketsSold.Should().Be(2);
        await _inner.Received(2).GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>());
        await _inner.Received(1).GetEventSummaryAsync("ev_other", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetOrdersAsync_FailedPull_KeepsCachedSummary()
    {
        _inner.GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSummary("ev_test")));
        _inner.GetOrdersAsync(null, "ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<VendorOrderDto>>(new HttpRequestException("vendor down")));

        await _decorator.GetEventSummaryAsync("ev_test");
        var pull = () => _decorator.GetOrdersAsync(null, "ev_test");
        await pull.Should().ThrowAsync<HttpRequestException>();
        await _decorator.GetEventSummaryAsync("ev_test");

        await _inner.Received(1).GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task GetEventSummaryAsync_LoadBeforeInvalidation_SkipsCache(bool expired)
    {
        var old = MakeSummary("ev_test", sold: 1);
        var current = MakeSummary("ev_test", sold: 2);
        var pending = new TaskCompletionSource<VendorEventSummaryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (expired)
        {
            _inner.GetEventSummaryAsync("ev_test").Returns(Task.FromResult(old));
            await _decorator.GetEventSummaryAsync("ev_test");
            _clock.Advance(Duration.FromMinutes(16));
        }
        _inner.GetEventSummaryAsync("ev_test").Returns(pending.Task, Task.FromResult(current));
        _inner.GetOrdersAsync(null, "ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<VendorOrderDto>>([]));
        var read = _decorator.GetEventSummaryAsync("ev_test");

        await _decorator.GetOrdersAsync(null, "ev_test");
        pending.SetResult(old);
        (await read).Should().BeSameAs(old);

        (await _decorator.GetEventSummaryAsync("ev_test")).Should().BeSameAs(current);
    }

    // Every other member forwards straight through, uncached. One test per member catches a
    // member the decorator silently swallowed, without synthesizing reflection arguments.

    [HumansFact]
    public async Task GetOrdersAsync_ForwardsToInner()
    {
        IReadOnlyList<VendorOrderDto> orders = [];
        _inner.GetOrdersAsync(null, "ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(orders));

        var result = await _decorator.GetOrdersAsync(null, "ev_test");

        result.Should().BeSameAs(orders);
        await _inner.Received(1).GetOrdersAsync(null, "ev_test", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetIssuedTicketsAsync_ForwardsToInner()
    {
        IReadOnlyList<VendorTicketDto> tickets = [];
        _inner.GetIssuedTicketsAsync(null, "ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(tickets));

        var result = await _decorator.GetIssuedTicketsAsync(null, "ev_test");

        result.Should().BeSameAs(tickets);
        await _inner.Received(1).GetIssuedTicketsAsync(null, "ev_test", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetCheckInsAsync_ForwardsToInner()
    {
        IReadOnlyList<VendorCheckInDto> checkIns = [];
        _inner.GetCheckInsAsync(null, "ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(checkIns));

        var result = await _decorator.GetCheckInsAsync(null, "ev_test");

        result.Should().BeSameAs(checkIns);
        await _inner.Received(1).GetCheckInsAsync(null, "ev_test", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GenerateDiscountCodesAsync_ForwardsToInner()
    {
        var spec = new DiscountCodeSpec(1, DiscountType.Fixed, 10m, null);
        var codes = new List<string> { "CODE-1" };
        _inner.GenerateDiscountCodesAsync(spec, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(codes));

        var result = await _decorator.GenerateDiscountCodesAsync(spec);

        result.Should().BeSameAs(codes);
        await _inner.Received(1).GenerateDiscountCodesAsync(spec, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task VoidIssuedTicketAsync_ForwardsToInner()
    {
        var expected = new VoidIssuedTicketResult("tkt_1", null);
        _inner.VoidIssuedTicketAsync("tkt_1", true, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(expected));

        var result = await _decorator.VoidIssuedTicketAsync("tkt_1", true);

        result.Should().Be(expected);
        await _inner.Received(1).VoidIssuedTicketAsync("tkt_1", true, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task IssueTicketAsync_ForwardsToInner()
    {
        var request = new IssueTicketRequest("ev_1", "tt_1", null, "Jane Doe", null, false, null);
        var expected = new VendorTicketDto("tkt_1", null, "Jane Doe", null, "Full Week", 0m, "valid");
        _inner.IssueTicketAsync(request, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(expected));

        var result = await _decorator.IssueTicketAsync(request);

        result.Should().Be(expected);
        await _inner.Received(1).IssueTicketAsync(request, Arg.Any<CancellationToken>());
    }

}
