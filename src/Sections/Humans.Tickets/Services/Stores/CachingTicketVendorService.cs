using Humans.Base.Caching;
using Humans.Base.Interfaces.Caching;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace Humans.Tickets.Services.Stores;

/// <summary>Caches the event summary for 15 minutes per event.</summary>
internal sealed class CachingTicketVendorService : ITicketVendorService
{
    private static readonly Duration EventSummaryCacheTtl = Duration.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly EventSummaryCache _eventSummaries;

    public CachingTicketVendorService(
        IServiceScopeFactory scopeFactory,
        IClock clock,
        ILogger<CachingTicketVendorService> logger)
    {
        _scopeFactory = scopeFactory;
        _eventSummaries = new EventSummaryCache(
            (eventId, ct) => WithInnerAsync(inner => inner.GetEventSummaryAsync(eventId, ct)),
            clock, EventSummaryCacheTtl, logger);
    }

    public ICacheStats EventSummaryCacheStats => _eventSummaries;

    public async Task<VendorEventSummaryDto> GetEventSummaryAsync(
        string eventId, CancellationToken ct = default)
    {
        var summary = await _eventSummaries.GetSummaryAsync(eventId, ct);
        return summary ?? throw new InvalidOperationException(
            $"Vendor event summary load for '{eventId}' returned no result.");
    }

    public Task<IReadOnlyList<string>> GenerateDiscountCodesAsync(
        DiscountCodeSpec spec, CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.GenerateDiscountCodesAsync(spec, ct));

    private async Task<TResult> WithInnerAsync<TResult>(Func<ITicketVendorService, Task<TResult>> action)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<ITicketVendorService>(TicketVendorServiceKeys.InnerServiceKey);
        return await action(inner);
    }

    private sealed class EventSummaryCache(
        Func<string, CancellationToken, Task<VendorEventSummaryDto>> loadSummary,
        IClock clock,
        Duration ttl,
        ILogger logger)
        : TrackedCache<string, CachedVendorEventSummary>("Tickets.VendorEventSummary", warmOnStartup: false, logger)
    {
        internal async ValueTask<VendorEventSummaryDto?> GetSummaryAsync(string eventId, CancellationToken ct)
        {
            var cached = await GetAsync(eventId, ct).ConfigureAwait(false);
            if (cached is not null && cached.ExpiresAt <= clock.GetCurrentInstant())
            {
                DeleteKey(eventId);
                cached = await GetAsync(eventId, ct).ConfigureAwait(false);
            }
            return cached?.Value;
        }

        protected override async ValueTask<CachedVendorEventSummary?> LoadRowAsync(string eventId, CancellationToken ct)
        {
            var summary = await loadSummary(eventId, ct);
            return new CachedVendorEventSummary(summary, clock.GetCurrentInstant() + ttl);
        }
    }

    private sealed record CachedVendorEventSummary(VendorEventSummaryDto Value, Instant ExpiresAt);
}
