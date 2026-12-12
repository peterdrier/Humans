using System.Security.Claims;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Enums;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Controllers;
using Humans.CityPlanning.Data;
using Humans.CityPlanning.Models;
using Humans.CityPlanning.Services;
using Humans.Containers;
using Humans.Containers.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Humans.CityPlanning.Tests;

/// <summary>
/// Container admin follows the route event, not the active event (CITY-1, CITY-6): the active event
/// is 2026's throughout, so any answer that mirrors it instead of the route's 2025 event is the bug.
/// </summary>
public sealed class CityPlanningContainerAdminEventTests : CityPlanningTestBase
{
    private const int PublicYear = 2026;
    private static readonly Guid RouteEvent = EventIdOf(2025);

    private readonly ICampService _campService = Substitute.For<ICampService>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly IContainerService _containerService = Substitute.For<IContainerService>();
    private readonly CityPlanningService _service;
    private readonly Guid _userId = Guid.NewGuid();

    public CityPlanningContainerAdminEventTests()
    {
        _campService.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new CampSettingsInfo(PublicYear, []));

        _service = new CityPlanningService(
            new CityPlanningRepository(CityPlanningDbFactory), Clock, _campService, _userService, Substitute.For<IAuditLogService>(), ActiveEvent(PublicYear), NewCaller());

        var testUser = new User { Id = _userId, UserName = "test@test.com", Email = "test@test.com", DisplayName = "Test User", BurnerName = "Test User" };
        _userService.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(testUser, [], [], profile: null)));
    }

    [HumansFact]
    public async Task CreateBarrioContainer_RedirectsToTheRouteEvent()
    {
        _containerService.CreateAsync(Arg.Any<ContainerData>(), Arg.Any<CancellationToken>())
            .Returns(new ContainerMutationResult<ContainerDto>(ContainerDtoFor(Guid.NewGuid())));
        var controller = CreateController(CampsRoles.CampsAdmin);

        var result = await controller.CreateBarrioContainer(
            RouteEvent, Guid.NewGuid(), new ContainerFormModel { Name = "Box" });

        AssertRedirectsToContainers(result, RouteEvent);
    }

    [HumansFact]
    public async Task CreateBarrioContainer_InvalidModel_RedirectsToTheRouteEvent()
    {
        var controller = CreateController(CampsRoles.CampsAdmin);
        controller.ModelState.AddModelError("Name", "Required");

        var result = await controller.CreateBarrioContainer(
            RouteEvent, Guid.NewGuid(), new ContainerFormModel());

        AssertRedirectsToContainers(result, RouteEvent);
    }

    [HumansFact]
    public async Task EditContainer_RedirectsToTheRouteEvent()
    {
        var id = Guid.NewGuid();
        _containerService.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(ContainerDtoFor(id));
        _containerService.UpdateAsync(id, Arg.Any<ContainerData>(), Arg.Any<CancellationToken>())
            .Returns(new ContainerMutationResult<ContainerDto>(ContainerDtoFor(Guid.NewGuid())));
        var controller = CreateController(CampsRoles.CampsAdmin);

        var result = await controller.EditContainer(
            RouteEvent, id, new ContainerFormModel { Name = "Box" });

        AssertRedirectsToContainers(result, RouteEvent);
    }

    [HumansFact]
    public async Task EditContainer_InvalidModel_RedirectsToTheRouteEvent()
    {
        var id = Guid.NewGuid();
        _containerService.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(ContainerDtoFor(id));
        var controller = CreateController(CampsRoles.CampsAdmin);
        controller.ModelState.AddModelError("Name", "Required");

        var result = await controller.EditContainer(
            RouteEvent, id, new ContainerFormModel());

        AssertRedirectsToContainers(result, RouteEvent);
    }

    [HumansFact]
    public async Task DeleteContainer_RedirectsToTheRouteEvent()
    {
        var id = Guid.NewGuid();
        _containerService.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(ContainerDtoFor(id));
        var controller = CreateController(CampsRoles.CampsAdmin);

        var result = await controller.DeleteContainer(RouteEvent, id);

        AssertRedirectsToContainers(result, RouteEvent);
    }

    [HumansTheory]
    [InlineData(2026, true)]
    [InlineData(2025, false)]
    public async Task Containers_PhaseToggle_OnlyForActiveEvent(int year, bool toggle)
    {
        _containerService.GetAdminOverviewAsync(EventIdOf(year), Arg.Any<CancellationToken>()).Returns([]);
        var controller = CreateController(CampsRoles.CampsAdmin);

        var result = await controller.Containers(EventIdOf(year));

        result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<OrgContainerIndexViewModel>()
            .Which.IsActiveEvent.Should().Be(toggle);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContainerMap_Lead_NeedsPlaceRequirement(bool placeAllowed)
    {
        var campId = SeedLeadCamp();
        object? target = null;
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(AuthorizationResult.Failed());
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(call =>
            {
                target = call.ArgAt<object?>(1);
                return call.ArgAt<IEnumerable<IAuthorizationRequirement>>(2).Single() == ContainerOperationRequirement.Place
                    && placeAllowed ? AuthorizationResult.Success() : AuthorizationResult.Failed();
            });
        var controller = CreateController(authorization);

        var result = await controller.ContainerMap(RouteEvent);

        if (placeAllowed) result.Should().BeOfType<ViewResult>();
        else result.Should().BeOfType<ForbidResult>();
        target.Should().Be(new ContainerAuthorizationTarget(campId) { EventSettingsId = RouteEvent });
    }

    [HumansFact]
    public async Task ContainerMap_NonLead_IsRefused()
    {
        _campService.GetCampsForEventAsync(RouteEvent, Arg.Any<CancellationToken>()).Returns([]);
        var controller = CreateController();

        var result = await controller.ContainerMap(RouteEvent);

        result.Should().BeOfType<ForbidResult>();
        CityPlanningDb.CityPlanningSettings.Should().BeEmpty();
    }

    /// <summary>
    /// The map's base layers come from the state API, which 404s with no active event — so the page
    /// itself 404s instead of rendering a map whose state fetch fails, even for a map admin.
    /// </summary>
    [HumansFact]
    public async Task ContainerMap_NoActiveEvent_IsNotFound()
    {
        var service = new CityPlanningService(
            new CityPlanningRepository(CityPlanningDbFactory), Clock, _campService, _userService, Substitute.For<IAuditLogService>(), ActiveEvent(null), NewCaller());
        var controller = CreateController(service, MapAdminAuthorization(), CampsRoles.CampsAdmin);

        var result = await controller.ContainerMap(RouteEvent);

        result.Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task PrintContainerPlacements_RouteEvent_ListsOnlyPlacedAssets()
    {
        var placed = ContainerDtoFor(Guid.NewGuid()) with
        {
            CampId = null,
            DepartmentId = Guid.NewGuid(),
            RegistrationNumber = "NC01",
            OwnerName = "Logistics",
        };
        var cleared = ContainerDtoFor(Guid.NewGuid());
        var unplaced = ContainerDtoFor(Guid.NewGuid());
        var placement = new ContainerPlacementDto(placed.Id, RouteEvent, "{}", null, null, null, Clock.GetCurrentInstant());
        _containerService.GetAllAsync(Arg.Any<CancellationToken>()).Returns([cleared, unplaced, placed]);
        _containerService.GetPlacementsForEventAsync(RouteEvent, Arg.Any<CancellationToken>())
            .Returns([placement, placement with { ContainerId = cleared.Id, LocationGeoJson = null }]);
        var controller = CreateController(CampsRoles.CampsAdmin);

        var result = await controller.PrintContainerPlacements(RouteEvent);

        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should()
            .BeOfType<ContainerPlacementSheetsViewModel>().Which;
        model.EventId.Should().Be(RouteEvent);
        model.Containers.Should().ContainSingle().Which.Should().Be(new ContainerWithPlacement(placed, placement));
    }

    [HumansFact]
    public async Task PrintContainerPlacements_NonAdmin_IsForbidden()
    {
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.CityPlanningMapAdmin)
            .Returns(AuthorizationResult.Failed());
        var controller = CreateController(authorization);

        var result = await controller.PrintContainerPlacements(RouteEvent);

        result.Should().BeOfType<ForbidResult>();
        await _containerService.DidNotReceive().GetAllAsync(Arg.Any<CancellationToken>());
    }

    private static void AssertRedirectsToContainers(IActionResult result, Guid eventId)
    {
        var redirect = result.Should().BeOfType<RedirectToActionResult>().Subject;
        redirect.ActionName.Should().Be(nameof(CityPlanningController.Containers));
        redirect.RouteValues.Should().NotBeNull();
        redirect.RouteValues["eventId"].Should().Be(eventId);
    }

    private static ContainerDto ContainerDtoFor(Guid id) =>
        new(id, Guid.NewGuid(), "Box", null, []);

    private Guid SeedLeadCamp()
    {
        var campId = Guid.NewGuid();
        var season = new CampSeasonInfo(
            Guid.NewGuid(), campId, 2025, null, "Lead Camp", string.Empty, string.Empty,
            [], CampSeasonStatus.Pending, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
            0, null, null, null, 0, null, null)
        {
            LeadUserIds = [_userId],
            EventSettingsId = RouteEvent,
        };
        _campService.GetCampsForEventAsync(RouteEvent, Arg.Any<CancellationToken>())
            .Returns([new CampInfo(campId, "lead-camp", string.Empty, string.Empty, false, 0, [season])]);
        return campId;
    }

    private CityPlanningController CreateController(params string[] roles) => CreateController(null, roles);

    private CityPlanningController CreateController(IAuthorizationService? authorization, params string[] roles) =>
        CreateController(_service, authorization ?? MapAdminAuthorization(), roles);

    private CityPlanningController CreateController(
        CityPlanningService service, IAuthorizationService authorization, params string[] roles)
    {
        var controller = new CityPlanningController(
            service, _containerService, Substitute.For<IStringLocalizer<ContainersResource>>(), _userService,
            authorization, NullLogger<CityPlanningController>.Instance);

        ActAs(_userId, roles);
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, _userId.ToString()) };
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test")),
        };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        return controller;
    }
}
