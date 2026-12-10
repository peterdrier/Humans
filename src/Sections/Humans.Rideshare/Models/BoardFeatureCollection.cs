using System.Text.Json;
using System.Text.Json.Nodes;
using Humans.Base.Extensions;
using Humans.Rideshare.Domain;
using Humans.Rideshare.Services;
using Humans.Rideshare.Services.Routing;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Rideshare.Models;

/// <summary>
/// One route per joinable trip (plus a point at its member end so the line is clickable at its origin), one pin per
/// active request, one point for the destination. Enum properties carry localized text the client renders verbatim.
/// </summary>
internal static class BoardFeatureCollection
{
    public static string Build(
        RideshareSnapshot snapshot,
        LocalDate date,
        RideshareDirection direction,
        Guid currentUserId,
        IReadOnlyDictionary<Guid, UserInfo> users,
        IStringLocalizer localizer,
        ILogger logger)
    {
        var features = new JsonArray();
        var settings = snapshot.Settings;

        foreach (var trip in snapshot.JoinableTrips(date, direction).OrderBy(t => t.DepartureDate).ThenBy(t => t.CreatedAt))
        {
            features.Add(Feature(TripGeometry(trip, settings, logger), TripProperties(trip, currentUserId, users, localizer)));
            features.Add(Feature(Point(trip.MemberLatitude, trip.MemberLongitude), new JsonObject
            {
                ["kind"] = "tripStart",
                ["id"] = trip.Id,
            }));
        }

        foreach (var request in snapshot.ActiveRequests(date, direction).OrderBy(r => r.DesiredDate).ThenBy(r => r.CreatedAt))
        {
            features.Add(Feature(Point(request.PickupLatitude, request.PickupLongitude),
                RequestProperties(request, currentUserId, users, localizer)));
        }

        if (settings is not null)
        {
            features.Add(Feature(Point(settings.DestinationLatitude, settings.DestinationLongitude), new JsonObject
            {
                ["kind"] = "destination",
                ["label"] = settings.DestinationLabel,
            }));
        }

        return new JsonObject { ["type"] = "FeatureCollection", ["features"] = features }.ToJsonString();
    }

    /// <summary>The valid stored route, else points in travel order (just the origin when alone).</summary>
    private static JsonNode TripGeometry(TripView trip, SettingsView? settings, ILogger logger)
    {
        if (!string.IsNullOrWhiteSpace(trip.RouteGeoJson))
        {
            var reason = "Expected a LineString with at least two valid positions.";
            try
            {
                using var document = JsonDocument.Parse(trip.RouteGeoJson);
                if (RoutingGeometry.IsLineString(document.RootElement))
                    return JsonNode.Parse(trip.RouteGeoJson)!;
            }
            catch (JsonException ex)
            {
                reason = ex.Message;
            }
            logger.LogWarning("Invalid stored route for rideshare trip {TripId}; using fallback: {Reason}", trip.Id, reason);
        }

        var coords = new JsonArray();
        var member = Coordinate(trip.MemberLatitude, trip.MemberLongitude);
        var vias = trip.Waypoints.Select(w => Coordinate(w.Latitude, w.Longitude)).ToList();
        var destination = settings is null ? null : Coordinate(settings.DestinationLatitude, settings.DestinationLongitude);

        if (trip.Direction == RideshareDirection.Inbound)
        {
            coords.Add(member);
            foreach (var v in vias) coords.Add(v);
            if (destination is not null) coords.Add(destination);
        }
        else
        {
            if (destination is not null) coords.Add(destination);
            foreach (var v in vias) coords.Add(v);
            coords.Add(member);
        }

        return coords.Count < 2
            ? Point(trip.MemberLatitude, trip.MemberLongitude)
            : new JsonObject { ["type"] = "LineString", ["coordinates"] = coords };
    }

    private static JsonObject TripProperties(TripView trip, Guid me, IReadOnlyDictionary<Guid, UserInfo> users, IStringLocalizer localizer)
    {
        var driver = users.GetValueOrDefault(trip.UserId);
        return new JsonObject
        {
            ["kind"] = "trip",
            ["id"] = trip.Id,
            ["driverName"] = driver?.BurnerName ?? string.Empty,
            ["driverUserId"] = trip.UserId,
            ["driverPictureUrl"] = driver?.ProfilePictureUrl,
            ["seatsRemaining"] = trip.SeatsRemaining,
            ["seatsOffered"] = trip.SeatsOffered,
            ["vehicleType"] = localizer.EnumDisplay(trip.VehicleType),
            ["luggageCapacity"] = localizer.EnumDisplay(trip.LuggageCapacity),
            ["costSharing"] = localizer.EnumDisplay(trip.CostSharing),
            ["costNote"] = trip.CostNote,
            ["departureDate"] = trip.DepartureDate.ToInvariantDate(),
            ["departureDateLabel"] = trip.DepartureDate.ToWeekdayDayMonth(),
            ["durationDays"] = trip.ExpectedDurationDays,
            ["willingToDetour"] = trip.WillingToDetour,
            ["restrictions"] = trip.Restrictions,
            ["placeLabel"] = trip.MemberPlaceLabel,
            ["isMine"] = trip.UserId == me,
        };
    }

    private static JsonObject RequestProperties(RequestView request, Guid me, IReadOnlyDictionary<Guid, UserInfo> users, IStringLocalizer localizer)
    {
        var rider = users.GetValueOrDefault(request.UserId);
        return new JsonObject
        {
            ["kind"] = "request",
            ["id"] = request.Id,
            ["riderName"] = rider?.BurnerName ?? string.Empty,
            ["riderUserId"] = request.UserId,
            ["riderPictureUrl"] = rider?.ProfilePictureUrl,
            ["partySize"] = request.PartySize,
            ["luggageLoad"] = localizer.EnumDisplay(request.LuggageLoad),
            ["canContributeToFuel"] = request.CanContributeToFuel,
            ["desiredDate"] = request.DesiredDate.ToInvariantDate(),
            ["desiredDateLabel"] = request.DesiredDate.ToWeekdayDayMonth(),
            ["placeLabel"] = request.PickupPlaceLabel,
            ["notes"] = request.Notes,
            ["isMine"] = request.UserId == me,
        };
    }

    private static JsonObject Feature(JsonNode geometry, JsonObject properties) =>
        new()
        {
            ["type"] = "Feature",
            ["geometry"] = geometry,
            ["properties"] = properties,
        };

    private static JsonObject Point(double latitude, double longitude) =>
        new()
        {
            ["type"] = "Point",
            ["coordinates"] = Coordinate(latitude, longitude),
        };

    /// <summary>GeoJSON order: [longitude, latitude].</summary>
    private static JsonArray Coordinate(double latitude, double longitude) => new(longitude, latitude);
}
