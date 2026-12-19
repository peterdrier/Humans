using Humans.Rideshare.Contracts;
using Humans.Base.Authorization;
using System.Collections;
using AwesomeAssertions;
using Humans.Base.Extensions;
using Humans.Notifications.Contracts;
using Humans.Rideshare.Domain;
using Humans.Rideshare.Data;
using Humans.Rideshare.Services;
using Humans.Rideshare.Services.Routing;
using Humans.Rideshare.Tests.Infrastructure;
using Humans.Settings.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using NodaTime;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Humans.Rideshare.Tests.Services;

/// <summary>
/// The inner <see cref="RideshareService"/>'s rules, one invariant per test
/// (<c>Docs/Rideshare.md</c> § Invariants and § Triggers).
/// </summary>
public sealed class RideshareServiceTests : RideshareTestHarness
{
    public enum MissingMutationTarget
    {
        UpdateOffer,
        CancelOffer,
        UpdateRequest,
        CancelRequest,
        ExpressInterestTrip,
        ExpressInterestRequest,
        AcceptInterest,
        DeclineInterest,
        WithdrawInterest,
    }

    [HumansTheory]
    [InlineData(MissingMutationTarget.UpdateOffer)]
    [InlineData(MissingMutationTarget.CancelOffer)]
    [InlineData(MissingMutationTarget.UpdateRequest)]
    [InlineData(MissingMutationTarget.CancelRequest)]
    [InlineData(MissingMutationTarget.ExpressInterestTrip)]
    [InlineData(MissingMutationTarget.ExpressInterestRequest)]
    [InlineData(MissingMutationTarget.AcceptInterest)]
    [InlineData(MissingMutationTarget.DeclineInterest)]
    [InlineData(MissingMutationTarget.WithdrawInterest)]
    public async Task MissingMutationTargets_ReturnNotFoundWithoutWriting(MissingMutationTarget target)
    {
        var actor = SeedUser();
        var missing = Guid.NewGuid();
        var trip = target == MissingMutationTarget.ExpressInterestRequest ? await SeedTripAsync(actor) : null;
        var service = NewService();

        var result = await (target switch
        {
            MissingMutationTarget.UpdateOffer => service.As(Caller, actor).UpdateOfferAsync(missing, NewTripSave()),
            MissingMutationTarget.CancelOffer => service.As(Caller, actor).CancelOfferAsync(missing),
            MissingMutationTarget.UpdateRequest => service.As(Caller, actor).UpdateRequestAsync(missing, NewRequestSave()),
            MissingMutationTarget.CancelRequest => service.As(Caller, actor).CancelRequestAsync(missing),
            MissingMutationTarget.ExpressInterestTrip => service.As(Caller, actor).ExpressInterestAsync(missing, null, 1, null),
            MissingMutationTarget.ExpressInterestRequest => service.As(Caller, actor).ExpressInterestAsync(trip!.Id, missing, 1, null),
            MissingMutationTarget.AcceptInterest => service.As(Caller, actor).AcceptInterestAsync(missing),
            MissingMutationTarget.DeclineInterest => service.As(Caller, actor).DeclineInterestAsync(missing),
            MissingMutationTarget.WithdrawInterest => service.As(Caller, actor).WithdrawInterestAsync(missing),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        });

        result.AccessFailure.Should().Be(RideshareAccessFailure.NotFound);
        result.Refusal.Should().BeNull();
        await using var ctx = OpenContext();
        (await ctx.Interests.CountAsync()).Should().Be(0);
        (await ctx.Requests.CountAsync()).Should().Be(0);
        (await ctx.Trips.CountAsync()).Should().Be(trip is null ? 0 : 1);
        Notifications.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateOffer_RefusesAnUnrepresentableTravelEnd_OnEitherLeg(bool inverseLeg)
    {
        var settings = await SeedSettingsAsync();
        if (inverseLeg)
        {
            settings.OutboundWindowStart = LocalDate.MaxIsoValue;
            settings.OutboundWindowEnd = LocalDate.MaxIsoValue;
            await Db.SaveChangesAsync();
        }
        var save = NewTripSave(departure: inverseLeg ? null : LocalDate.MaxIsoValue, durationDays: 2);

        var result = await NewService().As(Caller, SeedUser()).CreateOfferAsync(EventId, save);

        result.Refusal!.Key.Should().Be("Rideshare_InvalidDate");
        await using var ctx = OpenContext();
        (await ctx.Trips.CountAsync()).Should().Be(0);
    }

    [HumansTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task UpdateOffer_RequiresARepresentableTravelEnd(int durationDays)
    {
        var driver = SeedUser();
        var trip = await SeedTripAsync(driver);
        var result = await NewService().As(Caller, driver).UpdateOfferAsync(trip.Id,
            NewTripSave(departure: LocalDate.MaxIsoValue, durationDays: durationDays));

        await using var ctx = OpenContext();
        var stored = await ctx.Trips.SingleAsync();
        if (durationDays == 1)
        {
            result.Refusal.Should().BeNull();
            stored.DepartureDate.Should().Be(LocalDate.MaxIsoValue);
        }
        else
        {
            result.Refusal!.Key.Should().Be("Rideshare_InvalidDate");
            stored.DepartureDate.Should().Be(trip.DepartureDate);
        }
    }

    private static readonly GeoPoint Lyon = new(45.76, 4.84);
    private static readonly GeoPoint Bordeaux = new(44.84, -0.58);

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateOffer_SeedsTheInverseLeg(bool inbound)
    {
        // bool rather than the enum: the enum is section-internal and a public test method can't take it.
        var direction = inbound ? RideshareDirection.Inbound : RideshareDirection.Outbound;
        var settings = await SeedSettingsAsync();
        var driver = SeedUser("Ada");
        RouteProvider.GeocodeAsync("Lyon", Arg.Any<CancellationToken>()).Returns(Lyon);
        RouteProvider.GeocodeAsync("Bordeaux", Arg.Any<CancellationToken>()).Returns(Bordeaux);
        var departure = new LocalDate(Year, 7, 3);

        await NewService().As(Caller, driver).CreateOfferAsync(EventId, NewTripSave(direction, waypoints: ["Lyon", "Bordeaux"], departure: departure, seats: 2), CancellationToken.None);

        await using var ctx = OpenContext();
        var trips = await ctx.Trips.ToListAsync();
        trips.Should().HaveCount(2);
        var original = trips.Single(t => t.Direction == direction);
        var inverse = trips.Single(t => t.Direction != direction);

        var flipped = direction == RideshareDirection.Inbound ? RideshareDirection.Outbound : RideshareDirection.Inbound;
        original.Direction.Should().Be(direction);
        inverse.Direction.Should().Be(flipped);
        original.LinkedTripId.Should().Be(inverse.Id);
        inverse.LinkedTripId.Should().Be(original.Id);

        original.DepartureDate.Should().Be(departure);
        inverse.DepartureDate.Should().Be(direction == RideshareDirection.Inbound
            ? settings.OutboundWindowStart
            : settings.InboundWindowStart);

        WaypointLabels(original.WaypointsJson).Should().Equal("Lyon", "Bordeaux");
        WaypointLabels(inverse.WaypointsJson).Should().Equal("Bordeaux", "Lyon");

        inverse.UserId.Should().Be(driver);
        inverse.Year.Should().Be(Year);
        inverse.SeatsOffered.Should().Be(2);
        inverse.MemberPlaceLabel.Should().Be(original.MemberPlaceLabel);
        inverse.MemberLatitude.Should().Be(original.MemberLatitude);
        inverse.MemberLongitude.Should().Be(original.MemberLongitude);
        inverse.VehicleType.Should().Be(original.VehicleType);
        inverse.LuggageCapacity.Should().Be(original.LuggageCapacity);
        inverse.CostSharing.Should().Be(original.CostSharing);
        inverse.ExpectedDurationDays.Should().Be(original.ExpectedDurationDays);
        inverse.Status.Should().Be(TripStatus.Active);

        // Routes run member → vias → destination inbound, and the reverse outbound.
        var destination = new GeoPoint(settings.DestinationLatitude, settings.DestinationLongitude);
        var routed = RoutedPointLists();
        routed.Should().HaveCount(2);
        if (direction == RideshareDirection.Inbound)
        {
            routed[0].Should().Equal(DefaultPoint, Lyon, Bordeaux, destination);
            routed[1].Should().Equal(destination, Bordeaux, Lyon, DefaultPoint);
        }
        else
        {
            routed[0].Should().Equal(destination, Lyon, Bordeaux, DefaultPoint);
            routed[1].Should().Equal(DefaultPoint, Bordeaux, Lyon, destination);
        }
    }

    [HumansFact]
    public async Task CreateOffer_GeocodesTheMemberPlace_WhenCoordinatesAreMissing()
    {
        await SeedSettingsAsync();
        RouteProvider.GeocodeAsync("Berlin", Arg.Any<CancellationToken>())
            .Returns(new GeoPoint(52.52, 13.405));

        await NewService().As(Caller, SeedUser()).CreateOfferAsync(EventId, NewTripSave(place: "Berlin", latitude: null, longitude: null), CancellationToken.None);

        await using var ctx = OpenContext();
        var trip = await ctx.Trips.SingleAsync(t => t.Direction == RideshareDirection.Inbound, CancellationToken.None);
        trip.MemberLatitude.Should().Be(52.52);
        trip.MemberLongitude.Should().Be(13.405);
    }

    [HumansFact]
    public async Task CreateOffer_KeepsGivenCoordinates_WithoutGeocoding()
    {
        await SeedSettingsAsync();

        await NewService().As(Caller, SeedUser()).CreateOfferAsync(EventId, NewTripSave(place: "Berlin", latitude: 52.52, longitude: 13.405));

        await RouteProvider.DidNotReceive().GeocodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateOffer_UnknownPlace_Throws()
    {
        await SeedSettingsAsync();
        RouteProvider.GeocodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((GeoPoint?)null);

        var act = () => NewService().As(Caller, SeedUser()).CreateOfferAsync(EventId, NewTripSave(place: "Atlantis", latitude: null, longitude: null));

        (await act()).Refusal!.Args.Should().Contain("Atlantis");
        await using var ctx = OpenContext();
        (await ctx.Trips.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task CreateOffer_UnknownWaypoint_ThrowsNamingTheStop()
    {
        await SeedSettingsAsync();
        RouteProvider.GeocodeAsync("Nowhere Junction", Arg.Any<CancellationToken>()).Returns((GeoPoint?)null);

        var act = () => NewService().As(Caller, SeedUser()).CreateOfferAsync(EventId, NewTripSave(waypoints: ["Nowhere Junction"]));

        (await act()).Refusal!.Args.Should().Contain("Nowhere Junction");
    }

    [HumansFact]
    public async Task CreateOffer_NoRoute_StillSaves()
    {
        await SeedSettingsAsync();
        RouteProvider.GetRouteGeoJsonAsync(Arg.Any<IReadOnlyList<GeoPoint>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        await NewService().As(Caller, SeedUser()).CreateOfferAsync(EventId, NewTripSave(), CancellationToken.None);

        await using var ctx = OpenContext();
        var trips = await ctx.Trips.ToListAsync();
        trips.Should().HaveCount(2);
        trips.Should().OnlyContain(t => t.RouteGeoJson == null);
        Logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
    }

    [HumansFact]
    public async Task CreateOffer_WithoutSettingsForTheEvent_ReturnsARefusal()
    {
        var act = () => NewService().As(Caller, SeedUser()).CreateOfferAsync(EventId, NewTripSave());

        (await act()).Refusal!.Args.Should().Contain(Burn.EventName);
    }

    [HumansFact]
    public async Task UpdateOffer_OnACancelledTrip_ReturnsARefusal()
    {
        await SeedSettingsAsync();
        var driver = SeedUser();
        var trip = await SeedTripAsync(driver, status: TripStatus.Cancelled);

        var act = () => NewService().As(Caller, driver).UpdateOfferAsync(trip.Id, NewTripSave(seats: 4));

        (await act()).Refusal!.Key.Should().Be("Rideshare_Error_CancelledRideEdit");
    }

    [HumansFact]
    public async Task UpdateOffer_BelowAcceptedSeats_IsRefused()
    {
        await SeedSettingsAsync();
        var driver = SeedUser();
        var trip = await SeedTripAsync(driver, seatsOffered: 3);
        await SeedInterestAsync(SeedUser(), trip.Id, seats: 2, status: InterestStatus.Accepted);
        var service = NewService();

        var tooFew = () => service.As(Caller, driver).UpdateOfferAsync(trip.Id, NewTripSave(seats: 1));
        var refusal = (await tooFew()).Refusal!;
        refusal.Key.Should().Be("Rideshare_Error_SeatsBelowAccepted");
        refusal.Args.Should().Equal(2);

        await service.As(Caller, driver).UpdateOfferAsync(trip.Id, NewTripSave(seats: 2));
        await using var ctx = OpenContext();
        (await ctx.Trips.SingleAsync(t => t.Id == trip.Id)).SeatsOffered.Should().Be(2);
    }

    [HumansFact]
    public async Task UpdateOffer_RecomputesTheRoute_OnlyWhenTheGeometryChanges()
    {
        var settings = await SeedSettingsAsync();
        var driver = SeedUser();
        var trip = await SeedTripAsync(driver);
        RouteProvider.GeocodeAsync("Lyon", Arg.Any<CancellationToken>()).Returns(Lyon);
        var destination = new GeoPoint(settings.DestinationLatitude, settings.DestinationLongitude);
        var service = NewService();

        await service.As(Caller, driver).UpdateOfferAsync(trip.Id, NewTripSave(seats: 4, departure: new LocalDate(Year, 7, 5)));
        RoutedPointLists().Should().BeEmpty(because: "seats and dates do not move the line");

        await service.As(Caller, driver).UpdateOfferAsync(trip.Id, NewTripSave(waypoints: ["Lyon"]));
        RoutedPointLists().Should().HaveCount(1);
        RoutedPointLists()[0].Should().Equal(DefaultPoint, Lyon, destination);

        await service.As(Caller, driver).UpdateOfferAsync(trip.Id, NewTripSave(direction: RideshareDirection.Outbound, waypoints: ["Lyon"]));
        RoutedPointLists().Should().HaveCount(2);
        RoutedPointLists()[1].Should().Equal(destination, Lyon, DefaultPoint);
    }

    [HumansFact]
    public async Task UpdateOffer_RetriesTheRoute_WhenNoneWasStored()
    {
        await SeedSettingsAsync();
        var driver = SeedUser();
        var trip = await SeedTripAsync(driver);
        trip.RouteGeoJson = null;
        await Db.SaveChangesAsync();

        await NewService().As(Caller, driver).UpdateOfferAsync(trip.Id, NewTripSave());

        RoutedPointLists().Should().HaveCount(1);
        await using var ctx = OpenContext();
        (await ctx.Trips.SingleAsync(t => t.Id == trip.Id)).RouteGeoJson.Should().Be(DefaultRouteJson);
    }

    [HumansFact]
    public async Task CancelOffer_OnlyDriver_MayCancel()
    {
        var driver = SeedUser("Ada");
        var trip = await SeedTripAsync(driver);
        var service = NewService();

        var stranger = () => service.As(Caller, SeedUser("Bo")).CancelOfferAsync(trip.Id);
        (await stranger()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);

        Clock.AdvanceHours(1);
        var cancelledAt = Clock.GetCurrentInstant();
        await service.As(Caller, driver).CancelOfferAsync(trip.Id);
        Clock.AdvanceHours(1);
        await service.As(Caller, driver).CancelOfferAsync(trip.Id);

        await using var ctx = OpenContext();
        var stored = await ctx.Trips.SingleAsync(t => t.Id == trip.Id);
        stored.Status.Should().Be(TripStatus.Cancelled);
        stored.UpdatedAt.Should().Be(cancelledAt, because: "the second cancel is a no-op");
    }

    [HumansFact]
    public async Task CancelRequest_OnlyRider_MayCancel()
    {
        var rider = SeedUser("Ada");
        var request = await SeedRequestAsync(rider);
        var service = NewService();

        var stranger = () => service.As(Caller, SeedUser("Bo")).CancelRequestAsync(request.Id);
        (await stranger()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);

        Clock.AdvanceHours(1);
        var cancelledAt = Clock.GetCurrentInstant();
        await service.As(Caller, rider).CancelRequestAsync(request.Id);
        Clock.AdvanceHours(1);
        await service.As(Caller, rider).CancelRequestAsync(request.Id);

        await using var ctx = OpenContext();
        var stored = await ctx.Requests.SingleAsync(r => r.Id == request.Id);
        stored.Status.Should().Be(RequestStatus.Cancelled);
        stored.UpdatedAt.Should().Be(cancelledAt, because: "the second cancel is a no-op");
    }

    [HumansFact]
    public async Task UpdateOffer_ByAnotherHuman_ReturnsForbidden()
    {
        await SeedSettingsAsync();
        var trip = await SeedTripAsync(SeedUser("Ada"));

        var act = () => NewService().As(Caller, SeedUser("Bo")).UpdateOfferAsync(trip.Id, NewTripSave(seats: 4));

        (await act()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);
    }

    [HumansFact]
    public async Task UpdateRequest_OnACancelledRequest_ReturnsARefusal()
    {
        var rider = SeedUser();
        var request = await SeedRequestAsync(rider, status: RequestStatus.Cancelled);

        var act = () => NewService().As(Caller, rider).UpdateRequestAsync(request.Id, NewRequestSave(partySize: 2));

        (await act()).Refusal!.Key.Should().Be("Rideshare_Error_CancelledRequestEdit");
    }

    [HumansFact]
    public async Task UpdateRequest_ByAnotherHuman_ReturnsForbidden()
    {
        var request = await SeedRequestAsync(SeedUser("Ada"));

        var act = () => NewService().As(Caller, SeedUser("Bo")).UpdateRequestAsync(
            request.Id, NewRequestSave(partySize: 2));

        (await act()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);
    }

    [HumansFact]
    public async Task Snapshot_DerivesSeatsRemainingFromAcceptedInterestsOnly()
    {
        var driver = SeedUser("Ada");
        var open = await SeedTripAsync(driver, seatsOffered: 3);
        await SeedInterestAsync(SeedUser(), open.Id, seats: 2, status: InterestStatus.Accepted);
        await SeedInterestAsync(SeedUser(), open.Id, seats: 1, status: InterestStatus.Pending);
        await SeedInterestAsync(SeedUser(), open.Id, seats: 1, status: InterestStatus.Declined);
        await SeedInterestAsync(SeedUser(), open.Id, seats: 1, status: InterestStatus.Withdrawn);
        var full = await SeedTripAsync(driver, seatsOffered: 2);
        await SeedInterestAsync(SeedUser(), full.Id, seats: 2, status: InterestStatus.Accepted);

        var snapshot = await NewService().GetSnapshotAsync(EventId);

        var openView = snapshot.Trips.Single(t => t.Id == open.Id);
        openView.SeatsAccepted.Should().Be(2);
        openView.SeatsRemaining.Should().Be(1);
        openView.IsFull.Should().BeFalse();
        var fullView = snapshot.Trips.Single(t => t.Id == full.Id);
        fullView.SeatsAccepted.Should().Be(2);
        fullView.SeatsRemaining.Should().Be(0);
        fullView.IsFull.Should().BeTrue();
        fullView.IsJoinable.Should().BeFalse();
    }

    [HumansTheory]
    [InlineData("duplicate")]
    [InlineData("capacity")]
    [InlineData("decline")]
    [InlineData("withdraw")]
    public async Task InterestMutations_Concurrent_PreserveSeats(string scenario)
    {
        var driver = SeedUser("Driver");
        var rider = SeedUser("Rider");
        var trip = await SeedTripAsync(driver, seatsOffered: 1);
        var duplicate = string.Equals(scenario, "duplicate", StringComparison.Ordinal);
        var capacity = string.Equals(scenario, "capacity", StringComparison.Ordinal);
        var withdraw = string.Equals(scenario, "withdraw", StringComparison.Ordinal);
        var interest = duplicate ? null : await SeedInterestAsync(rider, trip.Id);
        var other = capacity ? await SeedInterestAsync(SeedUser("Other rider"), trip.Id) : interest;
        var pause = new PauseFirstRideshareSave();
        var options = new DbContextOptionsBuilder<RideshareDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(pause).Options;
        await using (var seed = new RideshareDbContext(options))
        {
            seed.Trips.Add(trip);
            await seed.SaveChangesAsync();
        }
        pause.Armed = true;
        var repository = new RideshareRepository(new TestDbContextFactory<RideshareDbContext>(options));
        var firstService = NewService(repository);
        var first = duplicate
            ? firstService.As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null)
            : withdraw
                ? firstService.As(Caller, rider).WithdrawInterestAsync(interest!.Id)
                : firstService.As(Caller, driver).AcceptInterestAsync(interest!.Id);
        Task<RideshareMutationResult> second;
        try
        {
            await Task.WhenAny(first, pause.Entered.Task).WaitAsync(TimeSpan.FromSeconds(10));
            if (first.IsCompleted) await first;
            pause.Entered.Task.IsCompleted.Should().BeTrue("the first interest save must be paused");
            var secondService = NewService(repository);
            second = duplicate
                ? secondService.As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null)
                : string.Equals(scenario, "decline", StringComparison.Ordinal)
                    ? secondService.As(Caller, driver).DeclineInterestAsync(interest!.Id)
                    : secondService.As(Caller, driver).AcceptInterestAsync(other!.Id);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        var results = await Task.WhenAll(first, second);

        await using var stored = new RideshareDbContext(options);
        var rows = await stored.Interests.ToListAsync();
        rows.Should().HaveCount(capacity ? 2 : 1);
        var expectedStatus = duplicate ? InterestStatus.Pending
            : withdraw ? InterestStatus.Withdrawn : InterestStatus.Accepted;
        rows.Should().ContainSingle(row => row.Status == expectedStatus);
        rows.Where(row => row.Status == InterestStatus.Accepted).Sum(row => row.Seats)
            .Should().BeLessThanOrEqualTo(trip.SeatsOffered);
        results[0].Refusal.Should().BeNull();
        results[1].Refusal.Should().NotBeNull();
        results[1].Refusal!.Key.Should().Be(duplicate
            ? "Rideshare_Error_AlreadyInterested"
            : capacity ? "Rideshare_Error_NotEnoughSeats" : "Rideshare_Error_InterestNotPending");
    }

    private sealed record Race(
        Guid Driver, Guid Rider, RideshareTrip Trip, RideshareInterest? Interest, RideshareRequest? Request);

    [HumansFact]
    public Task UpdateOffer_ConcurrentAccept_PreservesCapacity() => RunRaceAsync(
        seedInterest: true, seedRequest: false,
        (service, r) => service.As(Caller, r.Driver).UpdateOfferAsync(r.Trip.Id, NewTripSave(seats: 1)),
        (service, r) => service.As(Caller, r.Driver).AcceptInterestAsync(r.Interest!.Id),
        "Rideshare_Error_NotEnoughSeats");

    [HumansFact]
    public Task AcceptInterest_ConcurrentOfferEdit_PreservesCapacity() => RunRaceAsync(
        seedInterest: true, seedRequest: false,
        (service, r) => service.As(Caller, r.Driver).AcceptInterestAsync(r.Interest!.Id),
        (service, r) => service.As(Caller, r.Driver).UpdateOfferAsync(r.Trip.Id, NewTripSave(seats: 1)),
        "Rideshare_Error_SeatsBelowAccepted");

    [HumansFact]
    public Task UpdateOffer_ConcurrentCancel_CancelsOffer() => RunRaceAsync(
        seedInterest: false, seedRequest: false,
        (service, r) => service.As(Caller, r.Driver).UpdateOfferAsync(r.Trip.Id, NewTripSave(seats: 2)),
        (service, r) => service.As(Caller, r.Driver).CancelOfferAsync(r.Trip.Id),
        secondRefusalKey: null);

    [HumansFact]
    public Task UpdateRequest_ConcurrentCancel_CancelsRequest() => RunRaceAsync(
        seedInterest: false, seedRequest: true,
        (service, r) => service.As(Caller, r.Rider).UpdateRequestAsync(r.Request!.Id, NewRequestSave()),
        (service, r) => service.As(Caller, r.Rider).CancelRequestAsync(r.Request!.Id),
        secondRefusalKey: null);

    /// <summary>
    /// Pauses the first mutation just before its save, runs the second to completion, then resumes.
    /// A non-null <paramref name="secondRefusalKey"/> means the pair races for seats, so the second must be refused.
    /// </summary>
    private async Task RunRaceAsync(
        bool seedInterest, bool seedRequest,
        Func<RideshareService, Race, Task<RideshareMutationResult>> first,
        Func<RideshareService, Race, Task<RideshareMutationResult>> second,
        string? secondRefusalKey)
    {
        var driver = SeedUser("Driver");
        var rider = SeedUser("Rider");
        var trip = await SeedTripAsync(driver, seatsOffered: 2);
        var interest = seedInterest ? await SeedInterestAsync(rider, trip.Id, seats: 2) : null;
        var request = seedRequest ? await SeedRequestAsync(rider) : null;
        var race = new Race(driver, rider, trip, interest, request);
        var pause = new PauseFirstRideshareSave();
        var options = new DbContextOptionsBuilder<RideshareDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(pause).Options;
        await using (var seed = new RideshareDbContext(options))
        {
            seed.Trips.Add(trip);
            if (request is not null) seed.Requests.Add(request);
            await seed.SaveChangesAsync();
        }
        pause.Armed = true;
        var repository = new RideshareRepository(new TestDbContextFactory<RideshareDbContext>(options));
        var firstTask = first(NewService(repository), race);
        Task<RideshareMutationResult> secondTask;
        try
        {
            await Task.WhenAny(firstTask, pause.Entered.Task).WaitAsync(TimeSpan.FromSeconds(10));
            if (firstTask.IsCompleted) await firstTask;
            pause.Entered.Task.IsCompleted.Should().BeTrue("the first mutation must be paused before saving");
            secondTask = second(NewService(repository), race);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        var results = await Task.WhenAll(firstTask, secondTask);
        results[0].Refusal.Should().BeNull();
        await using var stored = new RideshareDbContext(options);
        if (secondRefusalKey is not null)
        {
            var offered = (await stored.Trips.SingleAsync()).SeatsOffered;
            var accepted = (await stored.Interests.ToListAsync())
                .Where(row => row.Status == InterestStatus.Accepted).Sum(row => row.Seats);
            accepted.Should().BeLessThanOrEqualTo(offered);
            results[1].Refusal.Should().NotBeNull();
            results[1].Refusal!.Key.Should().Be(secondRefusalKey);
        }
        else
        {
            results[1].Refusal.Should().BeNull();
            if (request is not null)
                (await stored.Requests.SingleAsync()).Status.Should().Be(RequestStatus.Cancelled);
            else
                (await stored.Trips.SingleAsync()).Status.Should().Be(TripStatus.Cancelled);
        }
    }

    private sealed class PauseFirstRideshareSave : SaveChangesInterceptor
    {
        private int _paused;
        public bool Armed { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries()
                    .Any(entry => (entry.State is EntityState.Added or EntityState.Modified)
                        && (entry.Entity is RideshareInterest or RideshareTrip or RideshareRequest))
                && Interlocked.CompareExchange(ref _paused, 1, 0) == 0)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    [HumansFact]
    public async Task AcceptInterest_BeyondTheRemainingSeats_ReturnsARefusal()
    {
        var driver = SeedUser("Ada");
        var trip = await SeedTripAsync(driver, seatsOffered: 2);
        await SeedInterestAsync(SeedUser(), trip.Id, seats: 1, status: InterestStatus.Accepted);
        var tooBig = await SeedInterestAsync(SeedUser(), trip.Id, seats: 2);

        var act = () => NewService().As(Caller, driver).AcceptInterestAsync(tooBig.Id);

        (await act()).Refusal!.Key.Should().Be("Rideshare_Error_NotEnoughSeats");
        await using var ctx = OpenContext();
        (await ctx.Interests.SingleAsync(i => i.Id == tooBig.Id)).Status.Should().Be(InterestStatus.Pending);
    }

    [HumansFact]
    public async Task ExpressInterest_BadTripOrSeats_IsRefused()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var cancelled = await SeedTripAsync(driver, status: TripStatus.Cancelled);
        var full = await SeedTripAsync(driver, seatsOffered: 1);
        await SeedInterestAsync(SeedUser("Cy"), full.Id, seats: 1, status: InterestStatus.Accepted);
        var service = NewService();

        var unavailable = () => service.As(Caller, rider).ExpressInterestAsync(cancelled.Id, null, 1, null);
        (await unavailable()).Refusal!.Key.Should().Be("Rideshare_Error_RideUnavailable");

        var zeroSeats = () => service.As(Caller, rider).ExpressInterestAsync(full.Id, null, 0, null);
        (await zeroSeats()).Refusal!.Key.Should().Be("Rideshare_Error_SeatsMinimum");

        var overCapacity = () => service.As(Caller, rider).ExpressInterestAsync(full.Id, null, 1, null);
        (await overCapacity()).Refusal!.Key.Should().Be("Rideshare_Error_NotEnoughSeats");
    }

    [HumansFact]
    public async Task WithdrawInterest_OfAnAcceptedOne_FreesTheSeats()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver, seatsOffered: 3);
        var accepted = await SeedInterestAsync(rider, trip.Id, seats: 2, status: InterestStatus.Accepted);
        var service = NewService();
        (await service.GetSnapshotAsync(EventId)).Trips.Single().SeatsRemaining.Should().Be(1);

        await service.As(Caller, rider).WithdrawInterestAsync(accepted.Id);

        (await service.GetSnapshotAsync(EventId)).Trips.Single().SeatsRemaining.Should().Be(3);
        await using var ctx = OpenContext();
        (await ctx.Interests.SingleAsync(i => i.Id == accepted.Id)).Status.Should().Be(InterestStatus.Withdrawn);
    }

    [HumansFact]
    public async Task AcceptAndDecline_NotPostingOwner_IsForbidden()
    {
        var trip = await SeedTripAsync(SeedUser("Ada"));
        var rider = SeedUser("Bo");
        var interest = await SeedInterestAsync(rider, trip.Id);
        var service = NewService();

        var accept = () => service.As(Caller, rider).AcceptInterestAsync(interest.Id);
        var decline = () => service.As(Caller, SeedUser("Cy")).DeclineInterestAsync(interest.Id);

        (await accept()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);
        (await decline()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);
    }

    [HumansFact]
    public async Task AcceptAndDecline_NotPending_IsRefused()
    {
        var driver = SeedUser("Ada");
        var trip = await SeedTripAsync(driver);
        var accepted = await SeedInterestAsync(SeedUser("Bo"), trip.Id, status: InterestStatus.Accepted);
        var declined = await SeedInterestAsync(SeedUser("Cy"), trip.Id, status: InterestStatus.Declined);
        var service = NewService();

        var acceptAgain = () => service.As(Caller, driver).AcceptInterestAsync(accepted.Id);
        (await acceptAgain()).Refusal!.Key.Should().Be("Rideshare_Error_InterestNotPending");

        var declineAgain = () => service.As(Caller, driver).DeclineInterestAsync(declined.Id);
        (await declineAgain()).Refusal!.Key.Should().Be("Rideshare_Error_InterestNotPending");
    }

    [HumansFact]
    public async Task AcceptInterest_OnAPinAnswer_IsTheRidersCall()
    {
        // The driver answered the rider's pin, so the rider — not the driver — owns the posting.
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var request = await SeedRequestAsync(rider);
        var interest = await SeedInterestAsync(driver, trip.Id, requestId: request.Id);
        var service = NewService();

        var byDriver = () => service.As(Caller, driver).AcceptInterestAsync(interest.Id);
        (await byDriver()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);

        await service.As(Caller, rider).AcceptInterestAsync(interest.Id);
        await using var ctx = OpenContext();
        (await ctx.Interests.SingleAsync(i => i.Id == interest.Id)).Status.Should().Be(InterestStatus.Accepted);
    }

    [HumansFact]
    public async Task AcceptInterest_PinAnswer_RechecksPinFits()
    {
        // Either side may have edited between the driver's answer and the rider's accept.
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver, departure: new LocalDate(Year, 7, 10));
        var cancelled = await SeedRequestAsync(rider, desiredDate: new LocalDate(Year, 7, 10), status: RequestStatus.Cancelled);
        var moved = await SeedRequestAsync(rider, desiredDate: new LocalDate(Year, 7, 12));
        var onCancelled = await SeedInterestAsync(driver, trip.Id, requestId: cancelled.Id);
        var onMoved = await SeedInterestAsync(driver, trip.Id, requestId: moved.Id);
        var service = NewService();

        var closed = () => service.As(Caller, rider).AcceptInterestAsync(onCancelled.Id);
        (await closed()).Refusal!.Key.Should().Be("Rideshare_Error_RequestClosed");
        var wrongDay = () => service.As(Caller, rider).AcceptInterestAsync(onMoved.Id);
        (await wrongDay()).Refusal!.Key.Should().Be("Rideshare_Error_RideNotOnRequestDate");

        await using var ctx = OpenContext();
        (await ctx.Interests.CountAsync(i => i.Status == InterestStatus.Accepted)).Should().Be(0);
    }

    [HumansFact]
    public async Task WithdrawInterest_ThirdParty_IsRefused()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var request = await SeedRequestAsync(rider);
        var onTrip = await SeedInterestAsync(rider, trip.Id);
        var onPin = await SeedInterestAsync(driver, trip.Id, requestId: request.Id);
        var service = NewService();

        var thirdParty = () => service.As(Caller, SeedUser("Cy")).WithdrawInterestAsync(onTrip.Id);
        (await thirdParty()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);

        await service.As(Caller, driver).WithdrawInterestAsync(onTrip.Id);   // the trip's driver owns this posting
        await service.As(Caller, rider).WithdrawInterestAsync(onPin.Id);     // the pin's rider owns that one

        await using var ctx = OpenContext();
        (await ctx.Interests.Where(i => i.Status == InterestStatus.Withdrawn).CountAsync()).Should().Be(2);
    }

    [HumansFact]
    public async Task WithdrawInterest_OnceDeclined_ReturnsARefusal()
    {
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(SeedUser("Ada"));
        var declined = await SeedInterestAsync(rider, trip.Id, status: InterestStatus.Declined);

        var act = () => NewService().As(Caller, rider).WithdrawInterestAsync(declined.Id);

        (await act()).Refusal!.Key.Should().Be("Rideshare_Error_InterestNotWithdrawable");
    }

    [HumansFact]
    public async Task ExpressInterest_InYourOwnTrip_ReturnsARefusal()
    {
        var driver = SeedUser("Ada");
        var trip = await SeedTripAsync(driver);

        var act = () => NewService().As(Caller, driver).ExpressInterestAsync(trip.Id, null, 1, null);

        (await act()).Refusal!.Key.Should().Be("Rideshare_Error_OwnRide");
    }

    [HumansFact]
    public async Task ExpressInterest_AlreadyPending_IsRefused()
    {
        var trip = await SeedTripAsync(SeedUser("Ada"));
        var rider = SeedUser("Bo");
        var service = NewService();
        await service.As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null);

        var again = () => service.As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null);

        (await again()).Refusal!.Key.Should().Be("Rideshare_Error_AlreadyInterested");
    }

    [HumansTheory]
    [InlineData(1000, false)]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    public async Task ExpressInterest_EnforcesTheStoredMessageLimit(int length, bool padded)
    {
        var trip = await SeedTripAsync(SeedUser("Ada"));
        var rider = SeedUser("Bo");
        var message = new string('x', length);

        var result = await NewService().As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, padded ? $"  {message}  " : message);

        await using var context = OpenContext();
        var interests = await context.Interests.Where(i => i.TripId == trip.Id).ToListAsync();
        if (length > 1000)
        {
            result.Refusal.Should().NotBeNull();
            result.Refusal!.Key.Should().Be("Rideshare_Error_MessageTooLong");
            result.Refusal.Args.Should().Equal(1000);
            interests.Should().BeEmpty();
        }
        else
        {
            result.Refusal.Should().BeNull();
            interests.Should().ContainSingle().Which.Message.Should().Be(message);
        }
    }

    [HumansFact]
    public async Task ExpressInterest_PinAnswer_RequiresMatchingTrip()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var request = await SeedRequestAsync(rider, desiredDate: new LocalDate(Year, 7, 10));
        var otherDay = await SeedTripAsync(driver, departure: new LocalDate(Year, 7, 1));
        var otherWay = await SeedTripAsync(driver, direction: RideshareDirection.Outbound, departure: new LocalDate(Year, 7, 10));
        var covering = await SeedTripAsync(driver, departure: new LocalDate(Year, 7, 9), durationDays: 2);
        var service = NewService();

        var wrongDay = () => service.As(Caller, driver).ExpressInterestAsync(otherDay.Id, request.Id, 0, null);
        (await wrongDay()).Refusal!.Key.Should().Be("Rideshare_Error_RideNotOnRequestDate");
        var wrongWay = () => service.As(Caller, driver).ExpressInterestAsync(otherWay.Id, request.Id, 0, null);
        (await wrongWay()).Refusal!.Key.Should().Be("Rideshare_Error_RideNotOnRequestDate");

        await service.As(Caller, driver).ExpressInterestAsync(covering.Id, request.Id, 0, null, CancellationToken.None);
        await using var ctx = OpenContext();
        (await ctx.Interests.SingleAsync(CancellationToken.None)).TripId.Should().Be(covering.Id);
    }

    [HumansTheory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public async Task PinAnswer_OtherOrUnassignedEvent_IsRefused(bool accepting, int unassignedSide)
    {
        var autumn = StubAutumnEvent();
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var request = await SeedRequestAsync(rider);
        trip.EventSettingsId = unassignedSide is 1 or 3 ? null : autumn.Id;
        request.EventSettingsId = unassignedSide is 2 or 3 ? null : EventId;
        if (unassignedSide == 1) request.EventSettingsId = autumn.Id;
        await Db.SaveChangesAsync();
        var interest = accepting ? await SeedInterestAsync(driver, trip.Id, requestId: request.Id) : null;
        var service = NewService();

        var result = accepting
            ? await service.As(Caller, rider).AcceptInterestAsync(interest!.Id)
            : await service.As(Caller, driver).ExpressInterestAsync(trip.Id, request.Id, 0, null);

        result.Refusal!.Key.Should().Be("Rideshare_Error_RideUnavailable");
        await using var ctx = OpenContext();
        if (accepting)
            (await ctx.Interests.SingleAsync()).Status.Should().Be(InterestStatus.Pending);
        else
            (await ctx.Interests.CountAsync()).Should().Be(0);
        Notifications.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinAnswer_UnassignedSide_IsRefused(bool unassignedTrip)
    {
        StubAutumnEvent();
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var request = await SeedRequestAsync(rider);
        if (unassignedTrip) trip.EventSettingsId = null;
        else request.EventSettingsId = null;
        await Db.SaveChangesAsync();
        var service = NewService();

        var sent = await service.As(Caller, driver).ExpressInterestAsync(trip.Id, request.Id, 0, null);
        sent.Refusal!.Key.Should().Be("Rideshare_Error_RideUnavailable");

        await using var ctx = OpenContext();
        (await ctx.Interests.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task ExpressInterest_AnsweringAPin_RequiresTheDriver()
    {
        var trip = await SeedTripAsync(SeedUser("Ada"));
        var request = await SeedRequestAsync(SeedUser("Bo"));

        var act = () => NewService().As(Caller, SeedUser("Cy")).ExpressInterestAsync(trip.Id, request.Id, 1, null);

        (await act()).AccessFailure.Should().Be(RideshareAccessFailure.Forbidden);
    }

    [HumansFact]
    public async Task ExpressInterest_ClosedOrOwnPin_IsRefused()
    {
        var driver = SeedUser("Ada");
        var trip = await SeedTripAsync(driver);
        var closed = await SeedRequestAsync(SeedUser("Bo"), status: RequestStatus.Cancelled);
        var own = await SeedRequestAsync(driver);
        var service = NewService();

        var answerClosed = () => service.As(Caller, driver).ExpressInterestAsync(trip.Id, closed.Id, 0, null);
        (await answerClosed()).Refusal!.Key.Should().Be("Rideshare_Error_RequestClosed");
        var answerOwn = () => service.As(Caller, driver).ExpressInterestAsync(trip.Id, own.Id, 0, null);
        (await answerOwn()).Refusal!.Key.Should().Be("Rideshare_Error_OwnRequest");
    }

    [HumansFact]
    public async Task ExpressInterest_PinAnswer_DefaultsSeatsToPartySize()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver, seatsOffered: 3);
        var request = await SeedRequestAsync(rider, partySize: 2);

        await NewService().As(Caller, driver).ExpressInterestAsync(trip.Id, request.Id, 0, null, CancellationToken.None);

        await using var ctx = OpenContext();
        var interest = await ctx.Interests.SingleAsync(CancellationToken.None);
        interest.Seats.Should().Be(2);
        interest.RequestId.Should().Be(request.Id);
        interest.FromUserId.Should().Be(driver);
        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestReceived, NotificationClass.Actionable, Arg.Any<NotificationPriority>(),
            "Ada can take you", Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == rider),
            Arg.Is<string?>(b => b!.Contains(request.PickupPlaceLabel) && b.Contains("2 seats")),
            "/Rideshare/Mine", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeclineInterest_Pending_StoresNoReason()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var interest = await SeedInterestAsync(rider, trip.Id);
        Clock.AdvanceHours(1);

        await NewService().As(Caller, driver).DeclineInterestAsync(interest.Id);

        await using var ctx = OpenContext();
        var declined = await ctx.Interests.SingleAsync(i => i.Id == interest.Id);
        declined.Status.Should().Be(InterestStatus.Declined);
        declined.RespondedAt.Should().Be(Clock.GetCurrentInstant());
        declined.Message.Should().BeNull();
        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestDeclined, NotificationClass.Informational, Arg.Any<NotificationPriority>(),
            "Ride update", Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == rider),
            "Ada wasn't able to offer a spot this time.",
            "/Rideshare/Mine", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DeclineInterest_PinAnswer_TellsDriver()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var request = await SeedRequestAsync(rider);
        var interest = await SeedInterestAsync(driver, trip.Id, requestId: request.Id);

        await NewService().As(Caller, rider).DeclineInterestAsync(interest.Id);

        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestDeclined, NotificationClass.Informational, Arg.Any<NotificationPriority>(),
            "Ride update", Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == driver),
            "Bo went with another ride this time.",
            "/Rideshare/Mine", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Snapshot_FittingActiveTrip_MarksRequestMatched()
    {
        var driver = SeedUser("Ada");
        var trip = await SeedTripAsync(driver, seatsOffered: 5);

        // Matched because the rider's own accepted interest exists (no RequestId).
        var byAuthor = SeedUser("Bo");
        var byAuthorRequest = await SeedRequestAsync(byAuthor);
        await SeedInterestAsync(byAuthor, trip.Id, status: InterestStatus.Accepted);

        // Offering someone else a seat does not satisfy the driver's own request.
        var driverRequest = await SeedRequestAsync(driver);

        // Matched because the driver's accepted answer points at the request.
        var byId = SeedUser("Cy");
        var byIdRequest = await SeedRequestAsync(byId);
        await SeedInterestAsync(driver, trip.Id, status: InterestStatus.Accepted, requestId: byIdRequest.Id);

        // Only a pending answer: not matched.
        var pendingOnly = SeedUser("Di");
        var pendingRequest = await SeedRequestAsync(pendingOnly);
        await SeedInterestAsync(driver, trip.Id, status: InterestStatus.Pending, requestId: pendingRequest.Id);

        // Accepted, but the trip was cancelled since: the rider is looking again.
        var cancelledTrip = await SeedTripAsync(driver, status: TripStatus.Cancelled);
        var strandedRider = SeedUser("Ed");
        var strandedRequest = await SeedRequestAsync(strandedRider);
        await SeedInterestAsync(strandedRider, cancelledTrip.Id, status: InterestStatus.Accepted);

        // Accepted onto a ride, but the request goes the other way or on another day.
        var returnTrip = await SeedTripAsync(driver, direction: RideshareDirection.Outbound);
        var otherDay = SeedUser("Fa");
        var otherDayRequest = await SeedRequestAsync(otherDay, desiredDate: new LocalDate(Year, 7, 10));
        await SeedInterestAsync(otherDay, trip.Id, status: InterestStatus.Accepted);
        var wrongWay = SeedUser("Gu");
        var wrongWayRequest = await SeedRequestAsync(wrongWay);
        await SeedInterestAsync(wrongWay, returnTrip.Id, status: InterestStatus.Accepted);

        var snapshot = await NewService().GetSnapshotAsync(EventId);

        snapshot.Requests.Single(r => r.Id == otherDayRequest.Id).IsMatched.Should().BeFalse();
        snapshot.Requests.Single(r => r.Id == wrongWayRequest.Id).IsMatched.Should().BeFalse();
        snapshot.Requests.Single(r => r.Id == byAuthorRequest.Id).IsMatched.Should().BeTrue();
        snapshot.Requests.Single(r => r.Id == byIdRequest.Id).IsMatched.Should().BeTrue();
        snapshot.Requests.Single(r => r.Id == pendingRequest.Id).IsMatched.Should().BeFalse();
        snapshot.Requests.Single(r => r.Id == strandedRequest.Id).IsMatched.Should().BeFalse();
        snapshot.Requests.Single(r => r.Id == driverRequest.Id).IsMatched.Should().BeFalse();
        snapshot.Stats().RidersStillLooking.Should().Be(5);
    }

    [HumansFact]
    public async Task ExpressInterest_TellsTheDriver()
    {
        var driver = SeedUser("Ada");
        var trip = await SeedTripAsync(driver);

        await NewService().As(Caller, SeedUser("Bo")).ExpressInterestAsync(trip.Id, null, 1, "Room for a tent?");

        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestReceived, NotificationClass.Actionable, Arg.Any<NotificationPriority>(),
            "Bo is interested in your ride", Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == driver),
            Arg.Is<string?>(b => b!.Contains("Paris") && b.Contains("1 seat") && b.Contains("Room for a tent?")),
            "/Rideshare/Mine", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public Task InterestReceived_ArchivedDriver_DeliversToSurvivor() => AssertDeliveredToSurvivorAsync(
        interestFromActor: true,
        (notices, interest, trip, _) => notices.InterestReceivedAsync(interest, trip, null));

    [HumansFact]
    public Task InterestAccepted_ArchivedRider_DeliversToSurvivor() => AssertDeliveredToSurvivorAsync(
        interestFromActor: false,
        (notices, interest, _, actor) => notices.InterestAcceptedAsync(interest, actor));

    [HumansFact]
    public Task InterestDeclined_ArchivedRider_DeliversToSurvivor() => AssertDeliveredToSurvivorAsync(
        interestFromActor: false,
        (notices, interest, _, actor) => notices.InterestDeclinedAsync(interest, actor));

    private async Task AssertDeliveredToSurvivorAsync(
        bool interestFromActor,
        Func<RideshareService, RideshareInterest, RideshareTrip, Guid, Task> notify)
    {
        var archived = Guid.NewGuid();
        var survivor = SeedUser("Ada");
        var actor = SeedUser("Bo");
        var recipient = await Users.GetUserInfoAsync(survivor);
        Users.GetUserInfoAsync(archived, Arg.Any<CancellationToken>()).Returns(recipient);
        var trip = await SeedTripAsync(archived);
        var interest = new RideshareInterest
        {
            Id = Guid.NewGuid(),
            TripId = trip.Id,
            Trip = trip,
            FromUserId = interestFromActor ? actor : archived,
            Seats = 1,
        };

        await notify(NewService(), interest, trip, actor);

        var delivery = Notifications.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        ((IReadOnlyList<Guid>)delivery[4]!).Should().Equal(survivor);
        ((CancellationToken)delivery[^1]!).CanBeCanceled.Should().BeFalse();
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task InterestNotification_MissingActorName_UsesRecipientLanguage(string language)
    {
        var resources = new System.Resources.ResourceManager(typeof(RideshareResource));
        var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
        var title = string.Format(culture, resources.GetString("Rideshare_NoticeInterestRide", culture)!,
            resources.GetString("Rideshare_NoticeHuman", culture));
        var driver = SeedUser("Ada");
        var rider = SeedUser(" ");
        var trip = await SeedTripAsync(driver);
        var recipient = await Users.GetUserInfoAsync(driver);
        Users.GetUserInfoAsync(driver, Arg.Any<CancellationToken>())
            .Returns(recipient! with { PreferredLanguage = language });
        using var actorCulture = new CultureScope("en");

        await NewService().As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null);

        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestReceived, NotificationClass.Actionable, Arg.Any<NotificationPriority>(),
            title, Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == driver),
            Arg.Any<string?>(), "/Rideshare/Mine", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
        System.Globalization.CultureInfo.CurrentUICulture.Name.Should().Be("en");
    }

    [HumansTheory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("invalid/culture")]
    [InlineData("pt")]
    public async Task InterestNotification_UnsupportedRecipientLanguage_FallsBackToEnglish(string language)
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var recipient = await Users.GetUserInfoAsync(driver);
        Users.GetUserInfoAsync(driver, Arg.Any<CancellationToken>())
            .Returns(recipient! with { PreferredLanguage = language });
        string englishDate;
        using (new CultureScope("en"))
            englishDate = trip.DepartureDate.ToWeekdayDayMonth();
        using var actorCulture = new CultureScope("fr");

        await NewService().As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null);

        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestReceived, NotificationClass.Actionable, Arg.Any<NotificationPriority>(),
            "Bo is interested in your ride", Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == driver),
            Arg.Is<string?>(b => b!.Contains(englishDate) && b.Contains("1 seat")),
            "/Rideshare/Mine", "Open Rideshare", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        System.Globalization.CultureInfo.CurrentUICulture.Name.Should().Be("fr");
        System.Globalization.CultureInfo.CurrentCulture.Name.Should().Be("fr");
    }

    [HumansFact]
    public async Task AcceptInterest_TellsTheAuthor()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var interest = await SeedInterestAsync(rider, trip.Id);
        Clock.AdvanceHours(1);

        await NewService().As(Caller, driver).AcceptInterestAsync(interest.Id);

        await using var ctx = OpenContext();
        var accepted = await ctx.Interests.SingleAsync(i => i.Id == interest.Id);
        accepted.Status.Should().Be(InterestStatus.Accepted);
        accepted.RespondedAt.Should().Be(Clock.GetCurrentInstant());
        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestAccepted, NotificationClass.Informational, Arg.Any<NotificationPriority>(),
            "You're in: ride with Ada", Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == rider),
            Arg.Any<string?>(), "/Rideshare/Mine", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AcceptInterest_AnsweredPin_TellsDriver()
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var pin = await SeedRequestAsync(rider);
        var answer = await SeedInterestAsync(driver, trip.Id, requestId: pin.Id);

        await NewService().As(Caller, rider).AcceptInterestAsync(answer.Id);

        await Notifications.Received(1).SendAsync(
            RideshareNotificationSources.RideshareInterestAccepted, NotificationClass.Informational, Arg.Any<NotificationPriority>(),
            "Bo accepted your offer of a ride", Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == driver),
            Arg.Any<string?>(), "/Rideshare/Mine", Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("express")]
    [InlineData("accept")]
    [InlineData("decline")]
    public async Task InterestMutations_NamePreparationFailure_DoesNotUndoSuccess(string action)
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var actor = string.Equals(action, "express", StringComparison.Ordinal) ? rider : driver;
        var failure = new IOException("name lookup failed");
        // The first lookup reads who the caller is; the name lookup after the write is the one that fails.
        Users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(await Users.GetUserInfoAsync(actor)),
                ValueTask.FromException<Humans.Users.Contracts.UserInfo?>(failure));
        var expectedStatus = InterestStatus.Pending;
        if (string.Equals(action, "express", StringComparison.Ordinal))
        {
            await NewService().As(Caller, rider).ExpressInterestAsync(trip.Id, null, 1, null, CancellationToken.None);
        }
        else
        {
            var interestId = (await SeedInterestAsync(rider, trip.Id)).Id;
            if (string.Equals(action, "accept", StringComparison.Ordinal))
            {
                await NewService().As(Caller, driver).AcceptInterestAsync(interestId);
                expectedStatus = InterestStatus.Accepted;
            }
            else
            {
                await NewService().As(Caller, driver).DeclineInterestAsync(interestId);
                expectedStatus = InterestStatus.Declined;
            }
        }

        await using var ctx = OpenContext();
        var stored = await ctx.Interests.SingleAsync(CancellationToken.None);
        stored.Status.Should().Be(expectedStatus);
        if (!string.Equals(action, "express", StringComparison.Ordinal))
            stored.RespondedAt.Should().Be(Clock.GetCurrentInstant());
        Notifications.ReceivedCalls().Should().BeEmpty();
        Logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Exception == failure);
    }

    [HumansFact]
    public async Task ExpressInterest_SurvivesANotificationFailure()
    {
        var trip = await SeedTripAsync(SeedUser("Ada"));
        Notifications.SendAsync(
                Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
                Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("mail is down"));

        await NewService().As(Caller, SeedUser("Bo")).ExpressInterestAsync(trip.Id, null, 1, null, CancellationToken.None);

        await using var ctx = OpenContext();
        (await ctx.Interests.SingleAsync(CancellationToken.None)).TripId.Should().Be(trip.Id);
        Logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Exception != null);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExpressInterest_CallerCancelled_CompletesNotification(bool cancelDuringLookup) =>
        AssertNotifiedAfterCancellationAsync(callerIsRider: true, InterestStatus.Pending, cancelDuringLookup,
            (service, tripId, _, ct) => service.ExpressInterestAsync(tripId, null, 1, null, ct));

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AcceptInterest_CallerCancelled_CompletesNotification(bool cancelDuringLookup) =>
        AssertNotifiedAfterCancellationAsync(callerIsRider: false, InterestStatus.Accepted, cancelDuringLookup,
            (service, _, interestId, ct) => service.AcceptInterestAsync(interestId!.Value, ct));

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeclineInterest_CallerCancelled_CompletesNotification(bool cancelDuringLookup) =>
        AssertNotifiedAfterCancellationAsync(callerIsRider: false, InterestStatus.Declined, cancelDuringLookup,
            (service, _, interestId, ct) => service.DeclineInterestAsync(interestId!.Value, ct));

    private async Task AssertNotifiedAfterCancellationAsync(
        bool callerIsRider, InterestStatus expectedStatus, bool cancelDuringLookup,
        Func<IRideshareService, Guid, Guid?, CancellationToken, Task<RideshareMutationResult>> mutate)
    {
        var driver = SeedUser("Ada");
        var rider = SeedUser("Bo");
        var trip = await SeedTripAsync(driver);
        var interestId = callerIsRider ? (Guid?)null : (await SeedInterestAsync(rider, trip.Id)).Id;
        var actor = callerIsRider ? rider : driver;
        var actorInfo = await Users.GetUserInfoAsync(actor);
        using var cancellation = new CancellationTokenSource();
        // The first lookup reads who the caller is; the name lookup after the write is the one under test.
        var lookups = 0;
        Users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>())
            .Returns(call => lookups++ == 0
                ? ValueTask.FromResult(actorInfo)
                : LookupActorAsync(call.Arg<CancellationToken>()));

        async ValueTask<Humans.Users.Contracts.UserInfo?> LookupActorAsync(CancellationToken token)
        {
            if (cancelDuringLookup) await cancellation.CancelAsync();
            token.ThrowIfCancellationRequested();
            return actorInfo;
        }

        Notifications.SendAsync(
                Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
                Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await cancellation.CancelAsync();
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            });
        var service = NewService();

        var result = await mutate(service.As(Caller, actor), trip.Id, interestId, cancellation.Token);

        result.Refusal.Should().BeNull();
        cancellation.IsCancellationRequested.Should().BeTrue();
        await using var ctx = OpenContext();
        var stored = await ctx.Interests.SingleAsync();
        stored.Status.Should().Be(expectedStatus);
        await Notifications.Received(1).SendAsync(
            Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), CancellationToken.None);
        Logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }

    [HumansFact]
    public async Task CreateOffer_NobodyCaller_IsDenied()
    {
        var act = () => NewService().CreateOfferAsync(EventId, NewTripSave());

        await act.Should().ThrowAsync<AccessDeniedException>();
        await using var ctx = OpenContext();
        (await ctx.Trips.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task SaveSettings_PlainMember_IsDenied()
    {
        var member = SeedUser("Member");
        Roles.IsUserAdminAsync(member, Arg.Any<CancellationToken>()).Returns(false);

        var act = () => NewService().As(Caller, member).SaveSettingsAsync(EventId, new RideshareSettingsData(
            "Elsewhere", 43.2, -2.4,
            new LocalDate(Year, 7, 1), new LocalDate(Year, 7, 10),
            new LocalDate(Year, 7, 12), new LocalDate(Year, 7, 20)));

        await act.Should().ThrowAsync<AccessDeniedException>();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SaveSettings_RideshareAdmin_IsAllowed()
    {
        var admin = SeedUser("Rideshare admin");
        Roles.IsUserAdminAsync(admin, Arg.Any<CancellationToken>()).Returns(false);
        Roles.HasActiveRoleAsync(admin, RideshareRoles.RideshareAdmin, Arg.Any<CancellationToken>()).Returns(true);

        var result = await NewService().As(Caller, admin).SaveSettingsAsync(EventId, new RideshareSettingsData(
            "Elsewhere", 43.2, -2.4,
            new LocalDate(Year, 7, 1), new LocalDate(Year, 7, 10),
            new LocalDate(Year, 7, 12), new LocalDate(Year, 7, 20)));

        result.Refusal.Should().BeNull();
    }

    [HumansFact]
    public async Task SaveSettings_SameEvent_Upserts()
    {
        var admin = SeedUser("Admin");
        var service = NewService();
        var save = new RideshareSettingsData(
            "Elsewhere", 43.2, -2.4,
            new LocalDate(Year, 7, 1), new LocalDate(Year, 7, 10),
            new LocalDate(Year, 7, 12), new LocalDate(Year, 7, 20));

        await service.As(Caller, admin).SaveSettingsAsync(EventId, save);

        await using var first = OpenContext();
        var row = await first.Settings.SingleAsync();
        row.Year.Should().Be(Year);
        row.EventSettingsId.Should().Be(EventId);
        row.DestinationLabel.Should().Be("Elsewhere");
        await AuditLog.Received(1).LogAsync(
            RideshareAuditActions.RideshareSettingsUpdated, RideshareAuditSubjectTypes.RideshareSettings, row.Id,
            Arg.Is<string>(d => d.Contains("Elsewhere")), admin, Arg.Any<Guid?>(), Arg.Any<string?>());

        await service.As(Caller, admin).SaveSettingsAsync(EventId, save with { DestinationLabel = "Somewhere else" });

        await using var second = OpenContext();
        var updated = await second.Settings.SingleAsync();
        updated.Id.Should().Be(row.Id);
        updated.DestinationLabel.Should().Be("Somewhere else");
        await AuditLog.Received(2).LogAsync(
            RideshareAuditActions.RideshareSettingsUpdated, RideshareAuditSubjectTypes.RideshareSettings, row.Id,
            Arg.Any<string>(), admin, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SaveSettings_UnassignedRowSameYear_IsNotAdopted()
    {
        var legacy = await SeedSettingsAsync();
        legacy.EventSettingsId = null;
        await Db.SaveChangesAsync();

        await NewService().As(Caller, SeedUser()).SaveSettingsAsync(EventId, new RideshareSettingsData(
            "Somewhere else", 43.2, -2.4,
            new LocalDate(Year, 7, 1), new LocalDate(Year, 7, 10),
            new LocalDate(Year, 7, 12), new LocalDate(Year, 7, 20)));

        await using var ctx = OpenContext();
        (await ctx.Settings.CountAsync()).Should().Be(2);
        var row = await ctx.Settings.SingleAsync(s => s.EventSettingsId == EventId);
        row.Id.Should().NotBe(legacy.Id);
        (await ctx.Settings.SingleAsync(s => s.Id == legacy.Id)).EventSettingsId.Should().BeNull();
        row.EventSettingsId.Should().Be(EventId);
        row.DestinationLabel.Should().Be("Somewhere else");
    }

    [HumansFact]
    public async Task Rides_SecondEventSameYear_StaySeparate()
    {
        var autumn = StubAutumnEvent();
        await SeedSettingsAsync();
        var summerTrip = await SeedTripAsync(SeedUser("Ada"));
        var service = NewService();
        await service.As(Caller, SeedUser()).SaveSettingsAsync(autumn.Id, new RideshareSettingsData(
            "Autumn site", 40.0, -3.0,
            new LocalDate(Year, 10, 1), new LocalDate(Year, 10, 3),
            new LocalDate(Year, 10, 5), new LocalDate(Year, 10, 7)));

        await service.As(Caller, SeedUser("Bo")).CreateOfferAsync(autumn.Id, NewTripSave(departure: new LocalDate(Year, 10, 2)), CancellationToken.None);

        var summer = await service.GetSnapshotAsync(EventId);
        summer.Settings!.DestinationLabel.Should().Be("Elsewhere");
        summer.Trips.Select(t => t.Id).Should().Equal(summerTrip.Id);

        var autumnSnapshot = await service.GetSnapshotAsync(autumn.Id);
        autumnSnapshot.EventName.Should().Be("Autumn Burn");
        autumnSnapshot.Settings!.DestinationLabel.Should().Be("Autumn site");
        autumnSnapshot.Trips.Should().HaveCount(2).And.NotContain(t => t.Id == summerTrip.Id);
    }

    [HumansFact]
    public async Task Snapshot_NoActiveEvent_IsEmpty()
    {
        await SeedSettingsAsync();
        await SeedTripAsync(SeedUser());
        var service = NewService();

        var snapshot = await service.GetSnapshotAsync(null);
        snapshot.Settings.Should().BeNull();
        snapshot.Trips.Should().BeEmpty();
        (await service.As(Caller, SeedUser()).CreateRequestAsync(null, NewRequestSave())).Refusal!.Key
            .Should().Be("Rideshare_Error_NotSetUp");
    }

    [HumansFact]
    public async Task GetSnapshot_IgnoresUnassignedRows_EvenWhenTheirYearMatches()
    {
        var settings = await SeedSettingsAsync();
        var trip = await SeedTripAsync(SeedUser());
        var request = await SeedRequestAsync(SeedUser());
        settings.EventSettingsId = null;
        trip.EventSettingsId = null;
        request.EventSettingsId = null;
        await Db.SaveChangesAsync();
        var assignedTrip = await SeedTripAsync(SeedUser());

        var snapshot = await NewService().GetSnapshotAsync(EventId);

        snapshot.Settings.Should().BeNull();
        snapshot.Trips.Select(t => t.Id).Should().Equal(assignedTrip.Id);
        snapshot.Requests.Should().BeEmpty();
        await using var ctx = OpenContext();
        (await ctx.Settings.SingleAsync(s => s.Id == settings.Id)).EventSettingsId.Should().BeNull();
        (await ctx.Trips.SingleAsync(t => t.Id == trip.Id)).EventSettingsId.Should().BeNull();
        (await ctx.Requests.SingleAsync(r => r.Id == request.Id)).EventSettingsId.Should().BeNull();
    }

    /// <summary>A second, later event in <see cref="RideshareTestHarness.Year"/>; the harness's event stays the earliest.</summary>
    private EventSettingsInfo StubAutumnEvent()
    {
        var autumn = BurnFixtures.Burn(eventName: "Autumn Burn", year: Year, gateOpeningDate: new LocalDate(Year, 10, 1));
        BurnSettings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>()).Returns([Burn, autumn]);
        return autumn;
    }

    [HumansFact]
    public async Task SaveSettings_RejectsAWindowThatEndsBeforeItStarts()
    {
        var act = () => NewService().As(Caller, SeedUser()).SaveSettingsAsync(
            EventId,
            new RideshareSettingsData("Elsewhere", 43.2, -2.4,
                new LocalDate(Year, 7, 10), new LocalDate(Year, 7, 1),
                new LocalDate(Year, 7, 12), new LocalDate(Year, 7, 20)));

        (await act()).Refusal!.Key.Should().Be("Rideshare_Error_WindowOrder");
        await AuditLog.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task SaveSettings_RequiresADestinationLabel()
    {
        var act = () => NewService().As(Caller, SeedUser()).SaveSettingsAsync(
            EventId,
            new RideshareSettingsData("  ", 43.2, -2.4,
                new LocalDate(Year, 7, 1), new LocalDate(Year, 7, 10),
                new LocalDate(Year, 7, 12), new LocalDate(Year, 7, 20)));

        (await act()).Refusal!.Key.Should().Be("Rideshare_Error_DestinationRequired");
        await using var ctx = OpenContext();
        (await ctx.Settings.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task Export_HumanWithNothing_ReturnsEmptySlices()
    {
        var slices = await NewService().ContributeForUserAsync(SeedUser(), CancellationToken.None);

        slices.Select(s => s.SectionName).Should().Equal(
            RideshareService.RideshareTrips, RideshareService.RideshareRequests, RideshareService.RideshareInterests);
        foreach (var slice in slices)
        {
            slice.Data.Should().NotBeNull();
            ((IEnumerable)slice.Data!).Cast<object>().Should().BeEmpty();
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_ListsOnlyTheHumansOwnRows(bool requestArchivedId)
    {
        var me = SeedUser("Me");
        var archived = SeedUser("Archived");
        var info = (await Users.GetUserInfoAsync(me))! with { MergedUserIds = [archived] };
        Users.GetUserInfoAsync(me, Arg.Any<CancellationToken>()).Returns(info);
        Users.GetUserInfoAsync(archived, Arg.Any<CancellationToken>()).Returns(info);
        var other = SeedUser("Other");
        var mine = await SeedTripAsync(me);
        var theirs = await SeedTripAsync(other);
        await SeedRequestAsync(me);
        await SeedRequestAsync(other);
        await SeedInterestAsync(me, theirs.Id);
        await SeedInterestAsync(other, mine.Id);

        var slices = await NewService().ContributeForUserAsync(requestArchivedId ? archived : me, CancellationToken.None);

        foreach (var slice in slices)
            ((IEnumerable)slice.Data!).Cast<object>().Should().HaveCount(1, because: $"{slice.SectionName} holds one row of mine");
    }

    [HumansFact]
    public async Task Erase_HumanWithRows_RemovesThem()
    {
        var me = SeedUser("Me");
        var other = SeedUser("Other");
        var myTrip = await SeedTripAsync(me);
        var theirTrip = await SeedTripAsync(other);
        var myRequest = await SeedRequestAsync(me);
        var theirRequest = await SeedRequestAsync(other);
        await SeedInterestAsync(me, theirTrip.Id);                                  // mine → gone
        await SeedInterestAsync(me, myTrip.Id, requestId: theirRequest.Id);         // mine → gone
        await SeedInterestAsync(other, myTrip.Id);                                  // theirs on my trip → cascades away
        await SeedInterestAsync(other, theirTrip.Id, requestId: myRequest.Id, status: InterestStatus.Accepted); // their seat for me → gone
        var theirOwnRider = await SeedInterestAsync(SeedUser("Rider"), theirTrip.Id);  // unrelated → stays
        var service = NewService();

        await service.EraseForUserAsync(me, CancellationToken.None);
        await service.EraseForUserAsync(me, CancellationToken.None);

        await using var ctx = OpenContext();
        (await ctx.Trips.Select(t => t.Id).ToListAsync()).Should().Equal(theirTrip.Id);
        (await ctx.Requests.Select(r => r.Id).ToListAsync()).Should().Equal(theirRequest.Id);
        (await ctx.Interests.Select(i => i.Id).ToListAsync()).Should().Equal(theirOwnRider.Id);
    }

    [HumansFact]
    public async Task Reassign_DuplicateRows_FoldOntoSurvivor()
    {
        var archived = SeedUser("Archived");
        var survivor = SeedUser("Survivor");
        var driver = SeedUser("Driver");
        var archivedTrip = await SeedTripAsync(archived);
        var survivorTrip = await SeedTripAsync(survivor);
        var driverTrip = await SeedTripAsync(driver);
        var archivedRequest = await SeedRequestAsync(archived);
        var survivorRequest = await SeedRequestAsync(survivor);
        var rider = await SeedInterestAsync(archived, driverTrip.Id);                                   // moves to survivor
        await SeedInterestAsync(archived, survivorTrip.Id);                       // self-interest → dropped
        await SeedInterestAsync(survivor, archivedTrip.Id);                // self-interest → dropped
        await SeedInterestAsync(survivor, survivorTrip.Id, requestId: archivedRequest.Id); // own request → dropped
        var driverAnswer = await SeedInterestAsync(driver, driverTrip.Id, requestId: archivedRequest.Id);           // stays, request now survivor's
        Clock.Advance(Duration.FromMinutes(1));
        await SeedInterestAsync(survivor, driverTrip.Id);                               // later pending duplicate → dropped
        var accepted = await SeedInterestAsync(archived, driverTrip.Id, status: InterestStatus.Accepted); // non-pending → kept
        var unrelated = await SeedInterestAsync(SeedUser("Other"), driverTrip.Id);
        var service = NewService();
        var now = Clock.GetCurrentInstant();

        await service.ReassignAsync(archived, survivor, Guid.NewGuid(), now, CancellationToken.None);
        await service.ReassignAsync(archived, survivor, Guid.NewGuid(), now, CancellationToken.None);

        await using var ctx = OpenContext();
        (await ctx.Trips.Where(t => t.UserId == archived).CountAsync()).Should().Be(0);
        (await ctx.Requests.Where(r => r.UserId == archived).CountAsync()).Should().Be(0);
        (await ctx.Interests.Where(i => i.FromUserId == archived).CountAsync()).Should().Be(0);
        var movedTrip = await ctx.Trips.SingleAsync(t => t.Id == archivedTrip.Id);
        movedTrip.UserId.Should().Be(survivor);
        movedTrip.UpdatedAt.Should().Be(now);
        (await ctx.Requests.SingleAsync(r => r.Id == archivedRequest.Id)).UserId.Should().Be(survivor);
        (await ctx.Requests.SingleAsync(r => r.Id == survivorRequest.Id)).UserId.Should().Be(survivor);
        (await ctx.Interests.Select(i => i.Id).ToListAsync())
            .Should().BeEquivalentTo([rider.Id, driverAnswer.Id, accepted.Id, unrelated.Id]);
        (await ctx.Interests.SingleAsync(i => i.Id == rider.Id)).FromUserId.Should().Be(survivor);
    }
}
