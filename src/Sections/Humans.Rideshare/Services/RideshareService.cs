using System.Globalization;
using System.Text.Json;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Base.Threading;
using Humans.Rideshare.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Notifications.Contracts;
using Humans.Rideshare.Data;
using Humans.Rideshare.Domain;
using Humans.Rideshare.Services.Routing;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using NodaTime;
using System.Resources;

namespace Humans.Rideshare.Services;

internal sealed class RideshareService(
    IRideshareRepository repository,
    IRouteProvider routeProvider,
    ISettingsService settingsService,
    IUserService users,
    ICurrentUserContext caller,
    ISystemRoleService roles,
    INotificationEmitter notifications,
    INotificationAutoResolve notificationResolve,
    IAuditLogService auditLog,
    IClock clock,
    ILogger<RideshareService> logger) : IRideshareService, INotificationMeterContributor
{
    internal const string RideshareTrips = "RideshareTrips";
    internal const string RideshareRequests = "RideshareRequests";
    internal const string RideshareInterests = "RideshareInterests";

    private static readonly TrackedLock InterestMutationLock = new("Rideshare.Interest");

    // camelCase + case-insensitive: WaypointsJson is {label, latitude, longitude}.
    private static readonly JsonSerializerOptions WaypointJsonOptions = new(JsonSerializerDefaults.Web);

    internal static string InterestSourceKey(Guid interestId) => $"rideshare-interest:{interestId}";

    public async Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(Guid viewerId, CancellationToken ct = default)
    {
        var viewer = await users.GetUserInfoAsync(viewerId, ct);
        if (viewer?.State != UserState.Active) return [];
        var evt = await FindEventAsync(settingsService.GetActiveEventSettings()?.Id, ct);
        if (evt is null) return [];
        var graph = await repository.GetEventGraphAsync(evt.Id, ct);
        var requests = graph.Requests.ToDictionary(r => r.Id);
        var interests = graph.Trips.Where(t => t.Status == TripStatus.Active)
            .SelectMany(trip => trip.Interests.Where(interest =>
            {
                if (interest.Status != InterestStatus.Pending) return false;
                if (interest.RequestId is not { } requestId)
                    return viewer.AllUserIds.Contains(trip.UserId);
                return requests.TryGetValue(requestId, out var request)
                    && viewer.AllUserIds.Contains(request.UserId) && CheckAnswerable(trip, request) is null;
            })).ToList();
        if (interests.Count == 0) return [];
        return [new NotificationMeter
        {
            Title = Notice(CultureInfo.CurrentUICulture, "Rideshare_Work_Answer"),
            Count = interests.Count,
            ActionUrl = MineUrl,
            Audience = Notice(CultureInfo.CurrentUICulture, "Rideshare_Work_Owner"),
            Priority = 3,
            PromptKeys = interests.Select(i => (RideshareNotificationSources.RideshareInterestReceived.Name, InterestSourceKey(i.Id))).ToList(),
        }];
    }

    public async Task<RideshareSnapshot> GetSnapshotAsync(Guid? eventSettingsId, CancellationToken ct = default)
    {
        var evt = await FindEventAsync(eventSettingsId, ct);
        if (evt is null)
            return new RideshareSnapshot(
                null, clock.GetCurrentInstant().InUtc().Year.ToString(CultureInfo.InvariantCulture), null, [], [], []);

        var graph = await repository.GetEventGraphAsync(evt.Id, ct);

        var interests = graph.Trips
            .SelectMany(t => t.Interests)
            .Select(i => new InterestView(
                i.Id, i.FromUserId, i.TripId, i.RequestId, i.Seats, i.Message, i.Status, i.CreatedAt))
            .ToList();
        var trips = graph.Trips
            .Select(ToView)
            .ToList();
        var activeTrips = graph.Trips.Where(t => t.Status == TripStatus.Active).ToDictionary(t => t.Id);
        var requests = graph.Requests
            .Select(r => ToView(r, interests, activeTrips))
            .ToList();

        return new RideshareSnapshot(
            evt.Id,
            evt.EventName,
            graph.Settings is null ? null : new RideshareSettingsData(
                graph.Settings.DestinationLabel, graph.Settings.DestinationLatitude, graph.Settings.DestinationLongitude,
                graph.Settings.InboundWindowStart, graph.Settings.InboundWindowEnd,
                graph.Settings.OutboundWindowStart, graph.Settings.OutboundWindowEnd),
            trips,
            requests,
            interests);
    }

    public async Task<RideshareMutationResult> CreateOfferAsync(
        Guid? eventSettingsId, TripSave save, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (ValidateTrip(save) is { } tripRefusal) return new(Refusal: tripRefusal);
        var evt = await FindEventAsync(eventSettingsId, ct);
        if (evt is null) return new(Refusal: NotSetUp());
        var settings = await repository.GetSettingsAsync(evt.Id, ct);
        if (settings is null) return new(Refusal: new("Rideshare_Error_NotSetUp", evt.EventName));
        var inverseDirection = Flip(save.Direction);
        var inverseDeparture = save.Direction == RideshareDirection.Inbound
            ? settings.OutboundWindowStart
            : settings.InboundWindowStart;
        if (ValidateTrip(save, inverseDeparture) is { } inverseRefusal) return new(Refusal: inverseRefusal);
        var (member, pointRefusal) = await ResolvePointAsync(save.MemberPlaceLabel, save.MemberLatitude, save.MemberLongitude, ct);
        if (pointRefusal is not null) return new(Refusal: pointRefusal);
        var (waypoints, waypointRefusal) = await GeocodeWaypointsAsync(save.WaypointLabels, [], ct);
        if (waypointRefusal is not null) return new(Refusal: waypointRefusal);
        var reversedWaypoints = waypoints.AsEnumerable().Reverse().ToList();
        var destination = new GeoPoint(settings.DestinationLatitude, settings.DestinationLongitude);
        var now = clock.GetCurrentInstant();

        var original = NewTrip(userId, evt, save.Direction, save.DepartureDate, now);
        Apply(original, save, member, waypoints);

        // The inverse leg: same car, same people, opposite way, first day of the other window.
        var inverse = NewTrip(userId, evt, inverseDirection, inverseDeparture, now);
        Apply(inverse, save, member, reversedWaypoints);

        original.LinkedTripId = inverse.Id;
        inverse.LinkedTripId = original.Id;

        original.RouteGeoJson = await RouteAsync(original.Direction, member, waypoints, destination, ct);
        inverse.RouteGeoJson = await RouteAsync(inverse.Direction, member, reversedWaypoints, destination, ct);

        await repository.AddTripsAsync([original, inverse], ct);
        return new();
    }

    public async Task<RideshareMutationResult> UpdateOfferAsync(Guid tripId, TripSave save, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        using var mutation = await InterestMutationLock.AcquireAsync(logger, ct);
        var trip = await repository.GetTripAsync(tripId, ct);
        if (trip is null) return new(AccessFailure: RideshareAccessFailure.NotFound);
        if (trip.UserId != actorUserId)
            return new(AccessFailure: RideshareAccessFailure.Forbidden);
        if (trip.Status == TripStatus.Cancelled)
            return new(Refusal: new("Rideshare_Error_CancelledRideEdit"));

        if (ValidateTrip(save) is { } tripRefusal) return new(Refusal: tripRefusal);
        var accepted = AcceptedSeats(trip);
        if (save.SeatsOffered < accepted)
            return new(Refusal: new("Rideshare_Error_SeatsBelowAccepted", accepted));

        var (member, pointRefusal) = await ResolvePointAsync(save.MemberPlaceLabel, save.MemberLatitude, save.MemberLongitude, ct);
        if (pointRefusal is not null) return new(Refusal: pointRefusal);
        var existingWaypoints = ParseWaypoints(trip.WaypointsJson);
        var (waypoints, waypointRefusal) = await GeocodeWaypointsAsync(save.WaypointLabels, existingWaypoints, ct);
        if (waypointRefusal is not null) return new(Refusal: waypointRefusal);

        var routeChanged = trip.Direction != save.Direction
            || trip.MemberLatitude != member.Latitude
            || trip.MemberLongitude != member.Longitude
            || !existingWaypoints.SequenceEqual(waypoints);

        Apply(trip, save, member, waypoints);
        trip.Direction = save.Direction;
        trip.DepartureDate = save.DepartureDate;

        // Recompute on a geometry change, and retry when the provider was down at save time.
        if (routeChanged || trip.RouteGeoJson is null)
        {
            var evt = await FindEventAsync(trip.EventSettingsId, ct);
            var settings = evt is null
                ? null
                : await repository.GetSettingsAsync(evt.Id, ct);
            if (settings is null)
                return new(Refusal: evt is null ? NotSetUp(trip.Year) : new("Rideshare_Error_NotSetUp", evt.EventName));
            var destination = new GeoPoint(settings.DestinationLatitude, settings.DestinationLongitude);
            trip.RouteGeoJson = await RouteAsync(trip.Direction, member, waypoints, destination, ct);
        }

        trip.UpdatedAt = clock.GetCurrentInstant();
        await repository.UpdateTripAsync(trip, ct);
        return new();
    }

    public async Task<RideshareMutationResult> CancelOfferAsync(Guid tripId, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        using var mutation = await InterestMutationLock.AcquireAsync(logger, ct);
        var trip = await repository.GetTripAsync(tripId, ct);
        if (trip is null) return new(AccessFailure: RideshareAccessFailure.NotFound);
        if (trip.UserId != actorUserId)
            return new(AccessFailure: RideshareAccessFailure.Forbidden);
        if (trip.Status == TripStatus.Cancelled)
            return new();

        trip.Status = TripStatus.Cancelled;
        trip.UpdatedAt = clock.GetCurrentInstant();
        await repository.UpdateTripAsync(trip, ct);
        foreach (var interest in trip.Interests.Where(i => i.Status == InterestStatus.Pending))
            await ResolveInterestAsync(interest.Id, actorUserId);
        return new();
    }

    public async Task<RideshareMutationResult> CreateRequestAsync(
        Guid? eventSettingsId, RequestSave save, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (ValidateRequest(save) is { } requestRefusal) return new(Refusal: requestRefusal);
        var evt = await FindEventAsync(eventSettingsId, ct);
        if (evt is null) return new(Refusal: NotSetUp());
        var (pickup, pointRefusal) = await ResolvePointAsync(save.PickupPlaceLabel, save.PickupLatitude, save.PickupLongitude, ct);
        if (pointRefusal is not null) return new(Refusal: pointRefusal);
        var now = clock.GetCurrentInstant();

        var request = new RideshareRequest
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Year = evt.Year,
            EventSettingsId = evt.Id,
            Status = RequestStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        Apply(request, save, pickup);

        await repository.AddRequestAsync(request, ct);
        return new();
    }

    public async Task<RideshareMutationResult> UpdateRequestAsync(Guid requestId, RequestSave save, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        using var mutation = await InterestMutationLock.AcquireAsync(logger, ct);
        var request = await repository.GetRequestAsync(requestId, ct);
        if (request is null) return new(AccessFailure: RideshareAccessFailure.NotFound);
        if (request.UserId != actorUserId)
            return new(AccessFailure: RideshareAccessFailure.Forbidden);
        if (request.Status == RequestStatus.Cancelled)
            return new(Refusal: new("Rideshare_Error_CancelledRequestEdit"));

        if (ValidateRequest(save) is { } requestRefusal) return new(Refusal: requestRefusal);
        var (pickup, pointRefusal) = await ResolvePointAsync(save.PickupPlaceLabel, save.PickupLatitude, save.PickupLongitude, ct);
        if (pointRefusal is not null) return new(Refusal: pointRefusal);

        Apply(request, save, pickup);
        request.UpdatedAt = clock.GetCurrentInstant();
        await repository.UpdateRequestAsync(request, ct);
        return new();
    }

    public async Task<RideshareMutationResult> CancelRequestAsync(Guid requestId, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        using var mutation = await InterestMutationLock.AcquireAsync(logger, ct);
        var request = await repository.GetRequestAsync(requestId, ct);
        if (request is null) return new(AccessFailure: RideshareAccessFailure.NotFound);
        if (request.UserId != actorUserId)
            return new(AccessFailure: RideshareAccessFailure.Forbidden);
        if (request.Status == RequestStatus.Cancelled)
            return new();

        request.Status = RequestStatus.Cancelled;
        request.UpdatedAt = clock.GetCurrentInstant();
        await repository.UpdateRequestAsync(request, ct);
        if (request.EventSettingsId is { } eventId)
        {
            var graph = await repository.GetEventGraphAsync(eventId, CancellationToken.None);
            foreach (var interest in graph.Trips.SelectMany(t => t.Interests)
                .Where(i => i.RequestId == request.Id && i.Status == InterestStatus.Pending))
                await ResolveInterestAsync(interest.Id, actorUserId);
        }
        return new();
    }

    public async Task<RideshareMutationResult> SaveSettingsAsync(
        Guid? eventSettingsId, RideshareSettingsData save, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(actorUserId, ct)
            && !await roles.HasActiveRoleAsync(actorUserId, RideshareRoles.RideshareAdmin, ct))
            throw new AccessDeniedException("Only Rideshare Admin or Admin does this.");
        var evt = await FindEventAsync(eventSettingsId, ct);
        if (evt is null) return new(Refusal: NotSetUp());
        if (string.IsNullOrWhiteSpace(save.DestinationLabel))
            return new(Refusal: new("Rideshare_Error_DestinationRequired"));
        if (save.InboundWindowEnd < save.InboundWindowStart || save.OutboundWindowEnd < save.OutboundWindowStart)
            return new(Refusal: new("Rideshare_Error_WindowOrder"));

        var settings = await repository.GetSettingsAsync(evt.Id, ct)
            ?? new RideshareSettings { Id = Guid.NewGuid(), Year = evt.Year };
        settings.EventSettingsId = evt.Id;
        settings.DestinationLabel = save.DestinationLabel.Trim();
        settings.DestinationLatitude = save.DestinationLatitude;
        settings.DestinationLongitude = save.DestinationLongitude;
        settings.InboundWindowStart = save.InboundWindowStart;
        settings.InboundWindowEnd = save.InboundWindowEnd;
        settings.OutboundWindowStart = save.OutboundWindowStart;
        settings.OutboundWindowEnd = save.OutboundWindowEnd;
        settings.UpdatedAt = clock.GetCurrentInstant();
        await repository.UpsertSettingsAsync(settings, ct);

        var description = string.Create(
            CultureInfo.InvariantCulture,
            $"Rideshare {evt.EventName}: destination '{settings.DestinationLabel}' ({settings.DestinationLatitude}, {settings.DestinationLongitude}); " +
            $"inbound {settings.InboundWindowStart.ToInvariantDate()} to {settings.InboundWindowEnd.ToInvariantDate()}; " +
            $"outbound {settings.OutboundWindowStart.ToInvariantDate()} to {settings.OutboundWindowEnd.ToInvariantDate()}");
        await auditLog.LogAsync(
            RideshareAuditActions.RideshareSettingsUpdated, RideshareAuditSubjectTypes.RideshareSettings, settings.Id, description, actorUserId);
        return new();
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        userId = (await users.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        var trips = await repository.GetTripsForUserAsync(userId, ct);
        var requests = await repository.GetRequestsForUserAsync(userId, ct);
        var interests = await repository.GetInterestsForUserAsync(userId, ct);

        // Collection sections are always lists, never null. RouteGeoJson is left out: it is
        // derived from the exported place + waypoints and is provider output, not their data.
        return
        [
            new UserDataSlice(RideshareTrips, trips
                .OrderBy(t => t.CreatedAt)
                .Select(t => new
                {
                    t.Id,
                    t.Year,
                    t.EventSettingsId,
                    Direction = t.Direction.ToString(),
                    t.MemberPlaceLabel,
                    t.MemberLatitude,
                    t.MemberLongitude,
                    Waypoints = ParseWaypoints(t.WaypointsJson),
                    DepartureDate = t.DepartureDate.ToInvariantDate(),
                    t.ExpectedDurationDays,
                    t.OvernightPlan,
                    VehicleType = t.VehicleType.ToString(),
                    t.SeatsOffered,
                    LuggageCapacity = t.LuggageCapacity.ToString(),
                    t.CapacityNote,
                    t.Restrictions,
                    t.WillingToDetour,
                    CostSharing = t.CostSharing.ToString(),
                    t.CostNote,
                    t.LinkedTripId,
                    Status = t.Status.ToString(),
                    CreatedAt = t.CreatedAt.ToIso8601(),
                    UpdatedAt = t.UpdatedAt.ToIso8601(),
                }).ToList()),
            new UserDataSlice(RideshareRequests, requests
                .OrderBy(r => r.CreatedAt)
                .Select(r => new
                {
                    r.Id,
                    r.Year,
                    r.EventSettingsId,
                    Direction = r.Direction.ToString(),
                    r.PickupPlaceLabel,
                    r.PickupLatitude,
                    r.PickupLongitude,
                    DesiredDate = r.DesiredDate.ToInvariantDate(),
                    r.PartySize,
                    LuggageLoad = r.LuggageLoad.ToString(),
                    r.CanContributeToFuel,
                    r.Notes,
                    Status = r.Status.ToString(),
                    CreatedAt = r.CreatedAt.ToIso8601(),
                    UpdatedAt = r.UpdatedAt.ToIso8601(),
                }).ToList()),
            new UserDataSlice(RideshareInterests, interests
                .OrderBy(i => i.CreatedAt)
                .Select(i => new
                {
                    i.Id,
                    i.TripId,
                    i.RequestId,
                    i.Seats,
                    i.Message,
                    Status = i.Status.ToString(),
                    CreatedAt = i.CreatedAt.ToIso8601(),
                    RespondedAt = i.RespondedAt.ToIso8601(),
                }).ToList()),
        ];
    }

    private async Task<EventSettingsInfo?> FindEventAsync(Guid? eventSettingsId, CancellationToken ct)
    {
        if (eventSettingsId is not { } id) return null;
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        return events.FirstOrDefault(e => e.Id == id);
    }

    private RideshareRefusal NotSetUp(int? year = null) =>
        new("Rideshare_Error_NotSetUp", year ?? clock.GetCurrentInstant().InUtc().Year);

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        repository.DeleteUserRowsAsync(userId, ct);

    /// <summary>Must stay idempotent.</summary>
    /// <summary>The caller's account, the survivor for a merged-away cookie; nobody and system callers are refused.</summary>
    private async Task<Guid> RequireUserIdAsync(CancellationToken ct) =>
        (caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null)
        ?? throw new AccessDeniedException("Only a signed-in member does this.");

    public Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct) =>
        repository.ReassignToUserAsync(mergedFromUserId, mergedToUserId, now, ct);

    private static RideshareRefusal? ValidateTrip(TripSave save, LocalDate? departure = null)
    {
        if (save.ExpectedDurationDays < 1)
            return new("Rideshare_Error_DurationMinimum");
        if (Period.Between(departure ?? save.DepartureDate, LocalDate.MaxIsoValue, PeriodUnits.Days).Days
            < save.ExpectedDurationDays - 1)
            return new("Rideshare_InvalidDate");
        if (save.SeatsOffered < 1)
            return new("Rideshare_Error_OfferSeatsMinimum");
        return null;
    }

    private static RideshareRefusal? ValidateRequest(RequestSave save)
    {
        if (save.PartySize < 1)
            return new("Rideshare_Error_PartyMinimum");
        return null;
    }

    private static RideshareTrip NewTrip(
        Guid userId, EventSettingsInfo evt, RideshareDirection direction, LocalDate departureDate, Instant now) =>
        new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Year = evt.Year,
            EventSettingsId = evt.Id,
            Direction = direction,
            DepartureDate = departureDate,
            Status = TripStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };

    /// <summary>The fields shared by an offer and its seeded inverse (everything but direction, date and links).</summary>
    private static void Apply(RideshareTrip trip, TripSave save, GeoPoint member, IReadOnlyList<Waypoint> waypoints)
    {
        trip.MemberPlaceLabel = save.MemberPlaceLabel.Trim();
        trip.MemberLatitude = member.Latitude;
        trip.MemberLongitude = member.Longitude;
        trip.WaypointsJson = waypoints.Count == 0 ? null : JsonSerializer.Serialize(waypoints, WaypointJsonOptions);
        trip.ExpectedDurationDays = save.ExpectedDurationDays;
        trip.OvernightPlan = Clean(save.OvernightPlan);
        trip.VehicleType = save.VehicleType;
        trip.SeatsOffered = save.SeatsOffered;
        trip.LuggageCapacity = save.LuggageCapacity;
        trip.CapacityNote = Clean(save.CapacityNote);
        trip.Restrictions = Clean(save.Restrictions);
        trip.WillingToDetour = save.WillingToDetour;
        trip.CostSharing = save.CostSharing;
        trip.CostNote = Clean(save.CostNote);
    }

    private static void Apply(RideshareRequest request, RequestSave save, GeoPoint pickup)
    {
        request.Direction = save.Direction;
        request.PickupPlaceLabel = save.PickupPlaceLabel.Trim();
        request.PickupLatitude = pickup.Latitude;
        request.PickupLongitude = pickup.Longitude;
        request.DesiredDate = save.DesiredDate;
        request.PartySize = save.PartySize;
        request.LuggageLoad = save.LuggageLoad;
        request.CanContributeToFuel = save.CanContributeToFuel;
        request.Notes = Clean(save.Notes);
    }

    private static RideshareDirection Flip(RideshareDirection direction) =>
        direction == RideshareDirection.Inbound ? RideshareDirection.Outbound : RideshareDirection.Inbound;

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyList<Waypoint> ParseWaypoints(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<Waypoint>>(json, WaypointJsonOptions) ?? [];

    private static TripView ToView(RideshareTrip t) => new(
        t.Id, t.UserId, t.Direction, t.MemberPlaceLabel, t.MemberLatitude, t.MemberLongitude,
        ParseWaypoints(t.WaypointsJson), t.RouteGeoJson, t.DepartureDate, t.ExpectedDurationDays, t.OvernightPlan,
        t.VehicleType, t.SeatsOffered, AcceptedSeats(t), t.LuggageCapacity, t.CapacityNote, t.Restrictions,
        t.WillingToDetour, t.CostSharing, t.CostNote, t.LinkedTripId, t.Status, t.CreatedAt);

    // Matched only by a ride that fits the request: same direction, travelling on its date.
    private static RequestView ToView(
        RideshareRequest r, IReadOnlyList<InterestView> interests, IReadOnlyDictionary<Guid, RideshareTrip> activeTrips) => new(
        r.Id, r.UserId, r.Direction, r.PickupPlaceLabel, r.PickupLatitude, r.PickupLongitude,
        r.DesiredDate, r.PartySize, r.LuggageLoad, r.CanContributeToFuel, r.Notes, r.Status,
        IsMatched: interests.Any(i => i.Status == InterestStatus.Accepted
            && (i.RequestId is { } requestId ? requestId == r.Id : i.FromUserId == r.UserId)
            && activeTrips.TryGetValue(i.TripId, out var trip)
            && trip.Direction == r.Direction && RideshareTrip.CoversDate(trip.DepartureDate, trip.ExpectedDurationDays, r.DesiredDate)),
        r.CreatedAt);

    public async Task<RideshareMutationResult> ExpressInterestAsync(
        Guid tripId, Guid? requestId, int seats, string? message, CancellationToken ct = default)
    {
        var fromUserId = await RequireUserIdAsync(ct);
        RideshareTrip? trip;
        RideshareRequest? request = null;
        RideshareInterest interest;
        using (await InterestMutationLock.AcquireAsync(logger, ct))
        {
            trip = await repository.GetTripAsync(tripId, ct);
            if (trip is null) return new(AccessFailure: RideshareAccessFailure.NotFound);
            if (trip.Status != TripStatus.Active)
                return new(Refusal: new("Rideshare_Error_RideUnavailable"));

            if (requestId is { } rid)
            {
                // Driver answering a pin: the seat comes from the driver's own trip.
                request = await repository.GetRequestAsync(rid, ct);
                if (request is null) return new(AccessFailure: RideshareAccessFailure.NotFound);
                if (trip.UserId != fromUserId)
                    return new(AccessFailure: RideshareAccessFailure.Forbidden);
                if (request.UserId == fromUserId)
                    return new(Refusal: new("Rideshare_Error_OwnRequest"));
                if (CheckAnswerable(trip, request) is { } answerRefusal) return new(Refusal: answerRefusal);
                if (seats == 0)
                    seats = request.PartySize;
            }
            else if (trip.UserId == fromUserId)
            {
                return new(Refusal: new("Rideshare_Error_OwnRide"));
            }

            if (seats < 1)
                return new(Refusal: new("Rideshare_Error_SeatsMinimum"));
            if (SeatsRemaining(trip) < seats)
                return new(Refusal: new("Rideshare_Error_NotEnoughSeats"));
            if (trip.Interests.Any(i => i.FromUserId == fromUserId && i.RequestId == requestId && i.Status == InterestStatus.Pending))
                return new(Refusal: new("Rideshare_Error_AlreadyInterested"));

            var cleanedMessage = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
            if (cleanedMessage is { Length: > 1000 })
                return new(Refusal: new("Rideshare_Error_MessageTooLong", 1000));

            interest = new RideshareInterest
            {
                Id = Guid.NewGuid(),
                FromUserId = fromUserId,
                TripId = trip.Id,
                RequestId = request?.Id,
                Seats = seats,
                Message = cleanedMessage,
                Status = InterestStatus.Pending,
                CreatedAt = clock.GetCurrentInstant(),
            };
            await repository.AddInterestAsync(interest, ct);
        }

        await InterestReceivedAsync(interest, trip, request);
        return new();
    }

    public async Task<RideshareMutationResult> AcceptInterestAsync(Guid interestId, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        RideshareInterest? interest;
        using (await InterestMutationLock.AcquireAsync(logger, ct))
        {
            (interest, var accessFailure) = await LoadInterestForOwnerAsync(interestId, actorUserId, ct);
            if (interest is null) return new(AccessFailure: accessFailure);
            if (interest.Status != InterestStatus.Pending)
                return new(Refusal: new("Rideshare_Error_InterestNotPending"));
            if (interest.Trip.Status != TripStatus.Active)
                return new(Refusal: new("Rideshare_Error_RideUnavailable"));
            if (interest.Request is { } request && CheckAnswerable(interest.Trip, request) is { } answerRefusal)
                return new(Refusal: answerRefusal);
            if (SeatsRemaining(interest.Trip) < interest.Seats)
                return new(Refusal: new("Rideshare_Error_NotEnoughSeats"));

            interest.Status = InterestStatus.Accepted;
            interest.RespondedAt = clock.GetCurrentInstant();
            await repository.UpdateInterestAsync(interest, ct);
        }

        await ResolveInterestAsync(interest.Id, actorUserId);
        await InterestAcceptedAsync(interest, actorUserId);
        return new();
    }

    public async Task<RideshareMutationResult> DeclineInterestAsync(Guid interestId, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        RideshareInterest? interest;
        using (await InterestMutationLock.AcquireAsync(logger, ct))
        {
            (interest, var accessFailure) = await LoadInterestForOwnerAsync(interestId, actorUserId, ct);
            if (interest is null) return new(AccessFailure: accessFailure);
            if (interest.Status != InterestStatus.Pending)
                return new(Refusal: new("Rideshare_Error_InterestNotPending"));

            interest.Status = InterestStatus.Declined;
            interest.RespondedAt = clock.GetCurrentInstant();
            await repository.UpdateInterestAsync(interest, ct);
        }

        await ResolveInterestAsync(interest.Id, actorUserId);
        await InterestDeclinedAsync(interest, actorUserId);
        return new();
    }

    public async Task<RideshareMutationResult> WithdrawInterestAsync(Guid interestId, CancellationToken ct = default)
    {
        var actorUserId = await RequireUserIdAsync(ct);
        using var mutation = await InterestMutationLock.AcquireAsync(logger, ct);
        var interest = await repository.GetInterestAsync(interestId, ct);
        if (interest is null) return new(AccessFailure: RideshareAccessFailure.NotFound);
        if (interest.FromUserId != actorUserId && PostingOwner(interest) != actorUserId)
            return new(AccessFailure: RideshareAccessFailure.Forbidden);
        if (interest.Status is not (InterestStatus.Pending or InterestStatus.Accepted))
            return new(Refusal: new("Rideshare_Error_InterestNotWithdrawable"));

        interest.Status = InterestStatus.Withdrawn;
        await repository.UpdateInterestAsync(interest, ct);
        await ResolveInterestAsync(interest.Id, actorUserId);
        return new();
    }

    /// <summary>
    /// A trip may answer a pin only while the pin is open and the trip still goes that way on that day.
    /// Checked when the driver answers and again when the rider accepts, since either side may have edited in between.
    /// </summary>
    private static RideshareRefusal? CheckAnswerable(RideshareTrip trip, RideshareRequest request)
    {
        if (request.Status != RequestStatus.Active)
            return new("Rideshare_Error_RequestClosed");
        if (trip.EventSettingsId is null || trip.EventSettingsId != request.EventSettingsId)
            return new("Rideshare_Error_RideUnavailable");
        if (trip.Direction != request.Direction || !RideshareTrip.CoversDate(trip.DepartureDate, trip.ExpectedDurationDays, request.DesiredDate))
            return new("Rideshare_Error_RideNotOnRequestDate");
        return null;
    }

    private async Task<(RideshareInterest? Interest, RideshareAccessFailure? Failure)> LoadInterestForOwnerAsync(
        Guid interestId, Guid actorUserId, CancellationToken ct)
    {
        var interest = await repository.GetInterestAsync(interestId, ct);
        if (interest is null) return (null, RideshareAccessFailure.NotFound);
        return PostingOwner(interest) == actorUserId
            ? (interest, null)
            : (null, RideshareAccessFailure.Forbidden);
    }

    /// <summary>Who answers: the rider when the interest answered their request, else the driver.</summary>
    private static Guid PostingOwner(RideshareInterest interest) =>
        interest.Request?.UserId ?? interest.Trip.UserId;

    internal static int AcceptedSeats(RideshareTrip trip) =>
        trip.Interests.Where(i => i.Status == InterestStatus.Accepted).Sum(i => i.Seats);

    internal static int SeatsRemaining(RideshareTrip trip) => trip.SeatsOffered - AcceptedSeats(trip);

    public async Task<(GeoPoint Point, RideshareRefusal? Refusal)> ResolvePointAsync(
        string label, double? latitude, double? longitude, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(label))
            return (default, new("Rideshare_Error_PlaceRequired"));
        if (latitude is { } lat && longitude is { } lng)
            return (new GeoPoint(lat, lng), null);

        var point = await routeProvider.GeocodeAsync(label.Trim(), ct);
        return point is { } resolved
            ? (resolved, null)
            : (default, new("Rideshare_Error_PlaceNotFound", label.Trim()));
    }

    /// <summary>Geocodes each label; a label already on the trip keeps its point (no provider call).</summary>
    public async Task<(IReadOnlyList<Waypoint> Waypoints, RideshareRefusal? Refusal)> GeocodeWaypointsAsync(
        IReadOnlyList<string> labels, IReadOnlyList<Waypoint> existing, CancellationToken ct)
    {
        var result = new List<Waypoint>();
        foreach (var raw in labels)
        {
            var label = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
            if (label is null) continue;

            var known = existing.FirstOrDefault(w => string.Equals(w.Label, label, StringComparison.OrdinalIgnoreCase));
            if (known is not null)
            {
                result.Add(known);
                continue;
            }

            var point = await routeProvider.GeocodeAsync(label, ct);
            if (point is null) return ([], new("Rideshare_Error_StopNotFound", label));
            result.Add(new Waypoint(label, point.Value.Latitude, point.Value.Longitude));
        }
        return (result, null);
    }

    /// <summary>
    /// Inbound: member → waypoints → destination. Outbound: destination → waypoints → member.
    /// Waypoints are stored in travel order, so they read the same way in both directions.
    /// A null route is stored as null and never blocks the save.
    /// </summary>
    public async Task<string?> RouteAsync(
        RideshareDirection direction, GeoPoint member, IReadOnlyList<Waypoint> waypoints, GeoPoint destination, CancellationToken ct)
    {
        var points = new List<GeoPoint>(waypoints.Count + 2);
        points.Add(direction == RideshareDirection.Inbound ? member : destination);
        points.AddRange(waypoints.Select(w => new GeoPoint(w.Latitude, w.Longitude)));
        points.Add(direction == RideshareDirection.Inbound ? destination : member);

        var route = await routeProvider.GetRouteGeoJsonAsync(points, ct);
        if (route is null)
        {
            logger.LogWarning(
                "No route for {Direction} trip from {Label}; saving without geometry",
                direction, direction == RideshareDirection.Inbound ? "member point" : "destination");
        }
        return route;
    }

    private async Task ResolveInterestAsync(Guid interestId, Guid actorUserId)
    {
        try
        {
            await notificationResolve.ResolveBySourceKeyAsync(RideshareNotificationSources.RideshareInterestReceived,
                InterestSourceKey(interestId), actorUserId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to resolve rideshare interest {InterestId}", interestId);
        }
    }

    private const string MineUrl = "/Rideshare/Mine";
    private static readonly ResourceManager NoticeResources = new(typeof(RideshareResource));

    public Task InterestReceivedAsync(
        RideshareInterest interest, RideshareTrip trip, RideshareRequest? request)
    {
        var recipient = request?.UserId ?? trip.UserId;
        var (titleKey, place, date) = request is null
            ? ("Rideshare_NoticeInterestRide", trip.MemberPlaceLabel, trip.DepartureDate)
            : ("Rideshare_NoticeCanTakeYou", request.PickupPlaceLabel, request.DesiredDate);

        return NotifyAsync(RideshareNotificationSources.RideshareInterestReceived, NotificationClass.Actionable, recipient, interest.FromUserId, (culture, name) =>
        {
            var body = Notice(culture, "Rideshare_NoticeTripDetails", place, date.ToWeekdayDayMonth(), SeatsText(interest.Seats, culture));
            if (interest.Message is not null)
                body += $"\n\"{interest.Message}\"";
            return (Notice(culture, titleKey, name), body);
        }, InterestSourceKey(interest.Id));
    }

    public Task InterestAcceptedAsync(RideshareInterest interest, Guid actorUserId) =>
        NotifyAsync(
            RideshareNotificationSources.RideshareInterestAccepted, NotificationClass.Informational, interest.FromUserId, actorUserId,
            // The rider accepting a driver's answer to their pin tells the driver, not a rider.
            (culture, name) => (Notice(culture, interest.RequestId is null ? "Rideshare_NoticeAccepted" : "Rideshare_NoticeOfferAccepted", name),
                Notice(culture, "Rideshare_NoticeTripDetails", interest.Trip.MemberPlaceLabel,
                    interest.Trip.DepartureDate.ToWeekdayDayMonth(), SeatsText(interest.Seats, culture))));

    public Task InterestDeclinedAsync(RideshareInterest interest, Guid actorUserId)
    {
        // Declines are private: neutral wording, no reason captured or shown.
        // A rider declining a driver's answer to their pin reads differently from a driver declining a rider.
        return NotifyAsync(
            RideshareNotificationSources.RideshareInterestDeclined, NotificationClass.Informational, interest.FromUserId, actorUserId,
            (culture, name) => (Notice(culture, "Rideshare_NoticeUpdate"),
                Notice(culture, interest.RequestId is null
                    ? "Rideshare_NoticeDeclinedOffer"
                    : "Rideshare_NoticeDeclinedRider", name)));
    }

    private static string SeatsText(int seats, CultureInfo culture) => seats == 1
        ? Notice(culture, "Rideshare_NoticeSeat")
        : Notice(culture, "Rideshare_NoticeSeats", seats);

    private static string Notice(CultureInfo culture, string key, params object[] args) =>
        string.Format(culture, NoticeResources.GetString(key, culture)!, args);

    // The interest write is committed: browser cancellation must not interrupt its notification.
    private async Task NotifyAsync(
        NotificationSourceDefinition source, NotificationClass notificationClass, Guid recipientUserId, Guid actorUserId,
        Func<CultureInfo, string, (string Title, string Body)> content, string? sourceKey = null)
    {
        try
        {
            var name = (await users.GetUserInfoAsync(actorUserId, CancellationToken.None))?.BurnerName;
            var recipient = await users.GetUserInfoAsync(recipientUserId, CancellationToken.None);
            var preferredLanguage = recipient?.PreferredLanguage;
            var language = preferredLanguage.IsSupportedCultureCode()
                ? preferredLanguage
                : CultureCatalog.DefaultCultureCode;
            string title, body, actionLabel;
            // CultureScope so ambient-culture formatting (ToWeekdayDayMonth) follows the recipient too.
            using (new CultureScope(language, logger))
            {
                var culture = CultureInfo.CurrentUICulture;
                if (string.IsNullOrWhiteSpace(name))
                    name = Notice(culture, "Rideshare_NoticeHuman");
                (title, body) = content(culture, name);
                actionLabel = Notice(culture, "Rideshare_NoticeOpen");
            }

            await notifications.SendAsync(
                source, notificationClass, NotificationPriority.Normal, title, [recipient?.Id ?? recipientUserId],
                body: body, actionUrl: MineUrl,
                actionLabel: actionLabel, sourceKey: sourceKey, cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send {Source} notification to {UserId}", source, recipientUserId);
        }
    }
}
