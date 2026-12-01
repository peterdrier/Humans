using JetBrains.Annotations;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Humans.Rideshare.Services.Routing;

/// <summary>Failures log and return <c>null</c>; requested cancellation propagates. Routing outages never block a save.</summary>
internal sealed class OpenRouteServiceClient(
    HttpClient httpClient,
    IOptions<RouteProviderOptions> options,
    ILogger<OpenRouteServiceClient> logger) : IRouteProvider
{
    private const int BodyLogLimit = 500;
    private bool _missingKeyWarned;

    public async Task<GeoPoint?> GeocodeAsync(string query, CancellationToken ct = default)
    {
        var key = ApiKeyOrNull();
        if (key is null || string.IsNullOrWhiteSpace(query)) return null;

        var url = $"{options.Value.BaseUrl.TrimEnd('/')}/geocode/search?api_key={Uri.EscapeDataString(key)}&text={Uri.EscapeDataString(query)}&size=1";
        try
        {
            using var response = await httpClient.GetAsync(url, ct);
            if (!await IsSuccessAsync(response, "geocode", ct)) return null;

            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var features = doc.RootElement.GetProperty("features");
            if (features.GetArrayLength() == 0) return null;

            // GeoJSON order: [longitude, latitude].
            var geometry = features[0].GetProperty("geometry");
            if (!RoutingGeometry.IsPoint(geometry))
                throw new JsonException("Geocode geometry must be a Point with finite coordinates within latitude/longitude bounds.");
            var coordinates = geometry.GetProperty("coordinates");
            return new GeoPoint(coordinates[1].GetDouble(), coordinates[0].GetDouble());
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            if (IsExpectedProviderFailure(ex))
                logger.LogWarning("OpenRouteService geocode failed for {Query}: {Reason}", query, ex.Message);
            else
                logger.LogError(ex, "OpenRouteService geocode failed for {Query}", query);
            return null;
        }
    }

    public async Task<string?> GetRouteGeoJsonAsync(IReadOnlyList<GeoPoint> points, CancellationToken ct = default)
    {
        var key = ApiKeyOrNull();
        if (key is null || points.Count < 2) return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"{options.Value.BaseUrl.TrimEnd('/')}/v2/directions/driving-car/geojson");
            request.Headers.TryAddWithoutValidation("Authorization", key);
            request.Content = JsonContent.Create(new DirectionsRequest(
                points.Select(p => new[] { p.Longitude, p.Latitude }).ToArray()));

            using var response = await httpClient.SendAsync(request, ct);
            if (!await IsSuccessAsync(response, "directions", ct)) return null;

            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var features = doc.RootElement.GetProperty("features");
            if (features.GetArrayLength() == 0) return null;

            var geometry = features[0].GetProperty("geometry");
            if (!RoutingGeometry.IsLineString(geometry))
                throw new JsonException("Directions geometry must be a LineString with at least two valid positions.");
            return geometry.GetRawText();
        }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            if (IsExpectedProviderFailure(ex))
                logger.LogWarning("OpenRouteService directions failed for {PointCount} points: {Reason}", points.Count, ex.Message);
            else
                logger.LogError(ex, "OpenRouteService directions failed for {PointCount} points", points.Count);
            return null;
        }
    }

    private string? ApiKeyOrNull()
    {
        var key = options.Value.ApiKey;
        if (!string.IsNullOrWhiteSpace(key)) return key;

        if (!_missingKeyWarned)
        {
            _missingKeyWarned = true;
            logger.LogWarning("ORS_API_KEY is not set; rideshare geocoding and routing are disabled");
        }
        return null;
    }

    private async Task<bool> IsSuccessAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return true;

        var body = await response.Content.ReadAsStringAsync(ct);
        logger.LogWarning(
            "OpenRouteService {Operation} returned {StatusCode}: {Body}",
            operation, (int)response.StatusCode,
            body.Length > BodyLogLimit ? body[..BodyLogLimit] : body);
        return false;
    }

    // Genuine caller cancellation propagates; everything else (transport, timeout,
    // malformed or unexpected JSON) is the provider being unavailable.
    private static bool IsProviderFailure(Exception ex, CancellationToken ct) =>
        ex is not OperationCanceledException || !ct.IsCancellationRequested;

    private static bool IsExpectedProviderFailure(Exception ex) =>
        ex is HttpRequestException or IOException or OperationCanceledException or JsonException
            or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException;

    // ORS expects lower-case "coordinates"; JsonContent's default web options camel-case it.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
    private sealed record DirectionsRequest(double[][] Coordinates);
}
