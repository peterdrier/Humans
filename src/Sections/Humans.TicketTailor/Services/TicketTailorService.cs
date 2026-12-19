using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Humans.Base.Extensions;
using Humans.Base.Http;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Humans.TicketTailor.Services;

/// <summary>Every method throws <see cref="HttpRequestException"/>.</summary>
internal sealed class TicketTailorService : ApiClientBase, ITicketVendorService
{
    private const string BaseUrl = "https://api.tickettailor.com/v1";

    private readonly ILogger<TicketTailorService> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public TicketTailorService(
        HttpClient httpClient,
        IOptions<TicketVendorSettings> settings,
        ILogger<TicketTailorService> logger) : base(httpClient, BaseUrl)
    {
        _logger = logger;

        var apiKey = settings.Value.ApiKey;
        if (!string.IsNullOrEmpty(apiKey))
        {
            var authBytes = Encoding.ASCII.GetBytes($"{apiKey}:");
            Http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Basic", Convert.ToBase64String(authBytes));
        }
    }

    protected override string ApiName => "TicketTailor";

    // Callers branch on HttpRequestException.StatusCode, 429 included, so every failure keeps that shape.
    protected override Exception Transient(string message, Exception? inner = null) =>
        new HttpRequestException(message, inner);

    protected override Exception Permanent(string message, HttpStatusCode? status = null, string? body = null) =>
        new HttpRequestException(message, null, status);

    protected override Exception Failure(HttpResponseMessage response, string body, string caller) =>
        new HttpRequestException(
            $"TicketTailor {caller}: {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)} {response.ReasonPhrase}",
            null, response.StatusCode);

    public async Task<VendorEventSummaryDto> GetEventSummaryAsync(
        string eventId, CancellationToken ct = default)
    {
        using var _ = _logger.TimeOperation();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/events/{eventId}");
        var raw = await SendRawAsync(request, ct);
        if (!raw.IsSuccessStatusCode)
            _logger.LogWarning(
                "TicketTailor event summary API returned {StatusCode} for event {EventId}",
                (int)raw.StatusCode, eventId);
        using var response = await EnsureSuccessAsync(raw, ct);

        TtEvent evt;
        try
        {
            evt = await response.Content.ReadFromJsonAsync<TtEvent>(JsonOptions, ct)
                ?? throw new HttpRequestException("TicketTailor event response is missing data.");
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException("TicketTailor event response could not be read.", ex);
        }
        if (string.IsNullOrWhiteSpace(evt.Name))
            throw new HttpRequestException("TicketTailor event response is missing required name.");
        if (evt.TotalIssuedTickets is not { } ticketsSold)
            throw new HttpRequestException("TicketTailor event response is missing required total_issued_tickets.");

        // Capacity is per ticket group: waves subdivide one pool, so summing ticket types overcounts.
        var totalCapacity = evt.TicketGroups?.Sum(g => g.MaxQuantity ?? 0) ?? 0;
        if (totalCapacity == 0)
            totalCapacity = evt.TicketTypes?.Sum(tt => tt.QuantityTotal ?? 0) ?? 0;
        return new VendorEventSummaryDto(
            EventName: evt.Name,
            TotalCapacity: totalCapacity,
            TicketsSold: ticketsSold,
            TicketsRemaining: totalCapacity - ticketsSold);
    }

    public async Task<IReadOnlyList<string>> GenerateDiscountCodesAsync(
        DiscountCodeSpec spec, CancellationToken ct = default)
    {
        using var _ = _logger.TimeOperation();
        var codes = new List<string>();
        for (var i = 0; i < spec.Count; i++)
        {
            var code = $"NOBO-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
            var percentage = spec.DiscountType == DiscountType.Percentage;
            var value = percentage ? spec.DiscountValue : spec.DiscountValue * 100m;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["code"] = code,
                ["name"] = code,
                ["type"] = percentage ? "percentage" : "fixed_amount",
                [percentage ? "price_percent" : "price"] = value.ToString("0.############################", CultureInfo.InvariantCulture),
            };
            if (spec.ExpiresAt is { } expires)
                fields["expires"] = expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/discounts");
            request.Content = new FormUrlEncodedContent(fields);
            using var response = await SendAsync(request, ct);

            TtDiscountCode? result;
            try
            {
                result = await response.Content.ReadFromJsonAsync<TtDiscountCode>(JsonOptions, ct);
            }
            catch (JsonException ex)
            {
                throw new HttpRequestException("TicketTailor discount response could not be read.", ex);
            }
            if (string.IsNullOrWhiteSpace(result?.Code))
                throw new HttpRequestException("TicketTailor discount response is missing required code.");
            codes.Add(result.Code);
        }

        _logger.LogInformation("Generated {Count} discount codes via TicketTailor", codes.Count);
        return codes;
    }

    // Internal, not private, for System.Text.Json.

    internal sealed record TtEvent(
        string? Name,
        int? TotalIssuedTickets,
        List<TtTicketType>? TicketTypes,
        List<TtTicketGroup>? TicketGroups);

    internal sealed record TtTicketType(
        int? QuantityTotal);

    internal sealed record TtTicketGroup(
        int? MaxQuantity);

    internal sealed record TtDiscountCode(
        string? Code);
}
