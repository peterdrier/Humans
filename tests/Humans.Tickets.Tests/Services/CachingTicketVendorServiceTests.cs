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

    private static VendorEventSummaryDto MakeSummary(int sold = 10) =>
        new(EventName: "Test Event", TotalCapacity: 100, TicketsSold: sold, TicketsRemaining: 100 - sold);

    [HumansFact]
    public async Task GetEventSummaryAsync_Miss_CallsInnerOnce()
    {
        var summary = MakeSummary();
        _inner.GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>()).Returns(Task.FromResult(summary));

        var result = await _decorator.GetEventSummaryAsync("ev_test");

        result.Should().Be(summary);
        await _inner.Received(1).GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetEventSummaryAsync_Hit_DoesNotCallInnerAgain()
    {
        _inner.GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSummary()));

        var first = await _decorator.GetEventSummaryAsync("ev_test");
        var second = await _decorator.GetEventSummaryAsync("ev_test");

        second.Should().Be(first);
        await _inner.Received(1).GetEventSummaryAsync("ev_test", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetEventSummaryAsync_Expired_Refreshes()
    {
        var old = MakeSummary(sold: 1);
        var current = MakeSummary(sold: 2);
        _inner.GetEventSummaryAsync("ev_test").Returns(Task.FromResult(old), Task.FromResult(current));

        (await _decorator.GetEventSummaryAsync("ev_test")).Should().BeSameAs(old);
        _clock.Advance(Duration.FromMinutes(16));

        (await _decorator.GetEventSummaryAsync("ev_test")).Should().BeSameAs(current);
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
}
