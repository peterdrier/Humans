using System.Security.Claims;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Contracts;
using Humans.CityPlanning.Controllers;
using Humans.CityPlanning.Data;
using Humans.CityPlanning.Services;
using Humans.Containers;
using Humans.Containers.Contracts;
using Microsoft.Extensions.Localization;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Humans.CityPlanning.Tests;

/// <summary>
/// Placement windows, scheduled times, and registration info live on
/// /Settings#city-planning; GeoJSON/containers/export stay on
/// <c>/CityPlanning/BarrioMap/Admin</c>, so the settings actions redirect to the tab
/// rather than back to that page.
/// </summary>
public sealed class CityPlanningControllerSettingsRedirectTests : CityPlanningTestBase
{
    private readonly ICampService _campService = Substitute.For<ICampService>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly CityPlanningController _controller;
    private readonly Guid _userId = Guid.NewGuid();

    public CityPlanningControllerSettingsRedirectTests()
    {
        _campService.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new CampSettingsInfo(2026, []));

        var service = new CityPlanningService(
            new CityPlanningRepository(CityPlanningDbFactory), Clock,
            Options.Create(new CityPlanningOptions { CityPlanningTeamSlug = "city-planning" }),
            _campService, Substitute.For<ITeamService>(), _userService, Substitute.For<IAuditLogService>(), ActiveEvent(2026), Substitute.For<IContainerService>());

        _controller = new CityPlanningController(
            service, Substitute.For<IContainerService>(), Substitute.For<IStringLocalizer<ContainersResource>>(), _userService,
            MapAdminAuthorization(service), NullLogger<CityPlanningController>.Instance);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, _userId.ToString()),
            new Claim(ClaimTypes.Role, CampsRoles.CampsAdmin),
        };
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test")),
        };
        _controller.ControllerContext = new ControllerContext { HttpContext = http };
        _controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());

        var testUser = new User { Id = _userId, UserName = "test@test.com", Email = "test@test.com", DisplayName = "Test User", BurnerName = "Test User" };
        _userService.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(UserInfo.Create(testUser, [], [], profile: null)));
    }

    [HumansFact]
    public async Task OpenPlacement_RedirectsToTheSettingsPageCityPlanningTab()
    {
        var result = await _controller.OpenPlacement(TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#city-planning");
    }

    [HumansFact]
    public async Task ClosePlacement_RedirectsToTheSettingsPageCityPlanningTab()
    {
        var result = await _controller.ClosePlacement(TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#city-planning");
    }

    [HumansFact]
    public async Task FollowPlacementSchedule_Done_RedirectsToSettingsTab()
    {
        var result = await _controller.FollowPlacementSchedule(TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#city-planning");
    }

    [HumansFact]
    public async Task UpdatePlacementSchedule_Done_RedirectsToSettingsTab()
    {
        var result = await _controller.UpdatePlacementSchedule(-30, -10, -5, TestContext.Current.CancellationToken);

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#city-planning");
    }

    [HumansTheory]
    [InlineData(nameof(CityPlanningController.FollowPlacementSchedule))]
    [InlineData(nameof(CityPlanningController.UpdatePlacementSchedule))]
    public void PlacementScheduleActions_DeclareTheMapAdminPolicy(string action)
    {
        var policies = typeof(CityPlanningController).GetMethod(action)!
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
            .Cast<AuthorizeAttribute>().Select(a => a.Policy);

        policies.Should().Contain(PolicyNames.CityPlanningMapAdmin);
    }

}
