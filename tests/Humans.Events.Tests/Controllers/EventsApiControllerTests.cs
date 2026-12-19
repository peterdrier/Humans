using Humans.Settings.Contracts;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Camps.Contracts;
using Humans.Events.Contracts;
using Humans.Events.Controllers;
using Humans.Events.Models;
using Humans.Events.Services;
using Humans.Events.Services.Dtos;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Events.Tests.Controllers;

/// <summary>
/// Host-attribution coverage for <see cref="EventsApiController"/> (US-26.3 / US-26.6).
/// The published-guide host falls back to the submitter's burner name for individual
/// events when no explicit host is set; camp events show their own host as-is and never
/// fall back to a submitter.
/// </summary>
public class EventsApiControllerTests
{
    private readonly IEventManagement _guide = Substitute.For<IEventManagement>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly ICampService _camps = Substitute.For<ICampService>();
    private readonly IUserService _users = Substitute.For<IUserService>();

    public EventsApiControllerTests()
    {
        // No guide settings → no event-settings/timezone/gate-date lookups in the action.
        _guide.GetGuideSettingsAsync(Arg.Any<CancellationToken>())
            .Returns((EventGuideSettingsView?)null);
    }

    public enum MemberAction
    {
        GetPreferences,
        UpdatePreferences,
        GetFavourites,
        AddFavourite,
        RemoveFavourite,
        GetEvents,
        DownloadCsv,
    }

    [HumansFact]
    public async Task GetEvents_IndividualEventNoHost_UsesSubmitterBurnerName()
    {
        var submitterId = Guid.NewGuid();
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [submitterId] = MakeUserInfo(submitterId, "Fire Dancer") });
        StubApprovedEvents(MakeEvent(campId: null, submitterId, host: null));

        var dto = await SingleResultAsync();

        dto.Host.Should().Be("Fire Dancer");
    }

    [HumansFact]
    public async Task GetEvents_IndividualEventWithHost_UsesHost()
    {
        var submitterId = Guid.NewGuid();
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [submitterId] = MakeUserInfo(submitterId, "Fire Dancer") });
        StubApprovedEvents(MakeEvent(campId: null, submitterId, host: "Explicit Host"));

        var dto = await SingleResultAsync();

        dto.Host.Should().Be("Explicit Host");
    }

    [HumansFact]
    public async Task GetEvents_CampEventWithoutHost_HostIsNull()
    {
        StubApprovedEvents(MakeEvent(campId: Guid.NewGuid(), Guid.NewGuid(), host: null));

        var dto = await SingleResultAsync();

        dto.Host.Should().BeNull();
    }

    [HumansFact]
    public async Task GetEvents_CampEventWithHost_UsesHost()
    {
        StubApprovedEvents(MakeEvent(campId: Guid.NewGuid(), Guid.NewGuid(), host: "Camp Host"));

        var dto = await SingleResultAsync();

        dto.Host.Should().Be("Camp Host");
    }

    [HumansFact]
    public async Task GetEvents_ApprovedList_OrdersByEventStart()
    {
        var (early, late) = StubTwoEvents(Guid.NewGuid(), Guid.NewGuid());

        var result = await BuildController().GetEvents(null, null, null, null);

        result.Should().BeOfType<OkObjectResult>().Which.Value
            .Should().BeAssignableTo<IEnumerable<GuideEventApiDto>>().Which
            .Select(e => e.Id).Should().Equal(early.Id, late.Id);
    }

    [HumansFact]
    public async Task GetBarrios_ApprovedList_OrdersByEventStart()
    {
        var earlyCamp = Guid.NewGuid();
        var lateCamp = Guid.NewGuid();
        StubTwoEvents(earlyCamp, lateCamp);

        var result = await BuildController().GetBarrios();

        result.Should().BeOfType<OkObjectResult>().Which.Value
            .Should().BeAssignableTo<IEnumerable<GuideCampApiDto>>().Which
            .Select(c => c.Id).Should().Equal(earlyCamp, lateCamp);
    }

    [HumansFact]
    public async Task GetBarrio_ApprovedList_OrdersByEventStart()
    {
        var camp = Guid.NewGuid();
        var (early, late) = StubTwoEvents(camp, camp);

        var result = await BuildController().GetBarrio(camp);

        result.Should().BeOfType<OkObjectResult>().Which.Value
            .Should().BeOfType<GuideCampDetailApiDto>().Which.Events
            .Select(e => e.Id).Should().Equal(early.Id, late.Id);
    }

    private (ApprovedEventView Early, ApprovedEventView Late) StubTwoEvents(Guid earlyCamp, Guid lateCamp)
    {
        var early = MakeEvent(earlyCamp, Guid.NewGuid(), null) with
        { StartAt = Instant.FromUtc(2026, 8, 1, 10, 0), };
        var late = MakeEvent(lateCamp, Guid.NewGuid(), null);
        StubApprovedEvents(late, early);
        return (early, late);
    }

    private void StubApprovedEvents(params ApprovedEventView[] events) =>
        _guide.GetApprovedEventsAsync(
                Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<Guid?>(), Arg.Any<string?>(),
                Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(events);

    private async Task<GuideEventApiDto> SingleResultAsync()
    {
        var controller = BuildController();
        var result = await controller.GetEvents(day: null, categorySlug: null, barrioId: null, q: null);
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var list = ok.Value.Should().BeAssignableTo<IEnumerable<GuideEventApiDto>>().Subject;
        return list.Should().ContainSingle().Subject;
    }

    [HumansFact]
    public async Task AddFavourite_ReturnsOutcomeResponse()
    {
        var controller = BuildController();
        var userId = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = userId }, [], [], null));
        var eventId = Guid.NewGuid();
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));
        var responses = new Dictionary<AddFavouriteOutcome, Type>
        {
            [AddFavouriteOutcome.EventUnavailable] = typeof(NotFoundResult),
            [AddFavouriteOutcome.InvalidDay] = typeof(BadRequestResult),
            [AddFavouriteOutcome.AlreadyExists] = typeof(ConflictObjectResult),
            [AddFavouriteOutcome.Added] = typeof(OkObjectResult),
        };
        foreach (var (outcome, responseType) in responses)
        {
            _guide.AddFavouriteAsync(userId, eventId, 999, Arg.Any<CancellationToken>()).Returns(outcome);

            var result = await controller.AddFavourite(eventId, 999);

            result.Should().BeOfType(responseType);
        }
    }

    public enum DependencyFailure
    {
        MissingKey,
        InvalidArgument,
    }

    [HumansTheory]
    [InlineData(DependencyFailure.MissingKey)]
    [InlineData(DependencyFailure.InvalidArgument)]
    public async Task AddFavourite_PropagatesDependencyFailures(DependencyFailure failureKind)
    {
        var controller = BuildController();
        var userId = Guid.NewGuid();
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = userId }, [], [], null));
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));
        var eventId = Guid.NewGuid();
        Exception failure = failureKind == DependencyFailure.MissingKey
            ? new KeyNotFoundException("Dependency failure")
            : new ArgumentOutOfRangeException(nameof(failureKind));
        _guide.AddFavouriteAsync(userId, eventId, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<AddFavouriteOutcome>(failure));

        var act = () => controller.AddFavourite(eventId, null);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
    }

    [HumansFact]
    public async Task GetCategories_OrdersByDisplayOrder()
    {
        var first = new EventCategoryView(Guid.NewGuid(), "First", "first", false, 1, true);
        var second = new EventCategoryView(Guid.NewGuid(), "Second", "second", false, 2, true);
        _guide.GetActiveCategoriesAsync(Arg.Any<CancellationToken>()).Returns([second, first]);

        var result = (await BuildController().GetCategories()).Should().BeOfType<OkObjectResult>().Subject;
        result.Value.Should().BeAssignableTo<IEnumerable<GuideCategoryApiDto>>().Subject
            .Select(c => c.Id).Should().Equal(first.Id, second.Id);
    }

    private EventsApiController BuildController()
    {
        var controller = new EventsApiController(_guide, _settings, _camps, _users, NullLogger<EventsApiController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    // Anonymous PWA caller — no per-user category exclusions.
                    User = new ClaimsPrincipal(new ClaimsIdentity()),
                },
            },
        };
        return controller;
    }

    private static ApprovedEventView MakeEvent(Guid? campId, Guid submitterId, string? host) => new(
        Id: Guid.NewGuid(),
        CampId: campId,
        GuideSharedVenueId: campId == null ? Guid.NewGuid() : null,
        SubmitterUserId: submitterId,
        CategoryId: Guid.NewGuid(),
        CategorySlug: "music",
        CategoryName: "Music",
        CategoryIsSensitive: false,
        VenueName: null,
        Title: "Test Event",
        Description: "Description",
        LocationNote: null,
        Host: host,
        StartAt: Instant.FromUtc(2026, 8, 1, 18, 0),
        DurationMinutes: 60,
        IsRecurring: false,
        RecurrenceDays: null,
        PriorityRank: 0);

    private static UserInfo MakeUserInfo(Guid userId, string burnerName)
    {
        var profile = UserFixtures.Profile();
        var user = new User
        {
            Id = userId,
            BurnerName = burnerName,
            FirstName = "Test",
            LastName = "Submitter",
            PreferredLanguage = "en",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
        };
        return UserInfo.Create(
            user: user,
            userEmails: [],
            externalLogins: [],
            profile: profile);
    }
}
