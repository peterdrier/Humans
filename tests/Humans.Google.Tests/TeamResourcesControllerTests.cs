using System.Globalization;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Google.Authorization;
using Humans.Google.Contracts;
using Humans.Google.Controllers;
using Humans.Google.Models;
using Humans.Google.Services;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using NodaTime;
using NSubstitute;
using Xunit;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;

namespace Humans.Google.Tests;

/// <summary>
/// The team Google-resources page (<c>/Google/Teams/{slug}/Resources</c>): every action resolves
/// the team by slug (404), gates on TeamsAdmin/Board/Admin or the department's resource managers
/// (403), and every per-resource action rejects a resource from another team (404).
/// </summary>
public class TeamResourcesControllerTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ITeamService _teams = Substitute.For<ITeamService>();
    private readonly ITeamResourceManagement _resources = Substitute.For<ITeamResourceManagement>();
    private readonly IGoogleSyncManagement _sync = Substitute.For<IGoogleSyncManagement>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly TeamInfo _team = Team(Guid.NewGuid(), parentTeamId: null);
    private FakeCurrentUserContext Caller { get; } = new();

    public TeamResourcesControllerTests()
    {
        Caller.AsUser(_userId);
        _users.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>()).Returns(
            new ValueTask<UserInfo?>(UserInfo.Create(new User { Id = _userId }, [], [], null)));
        _teams.GetTeamBySlugAsync(_team.Slug, Arg.Any<CancellationToken>()).Returns(_team);
        _resources.GetTeamResourcesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        _resources.GetServiceAccountEmailAsync(Arg.Any<CancellationToken>()).Returns("service@example.com");
    }

    [HumansTheory]
    [InlineData("foreign")]
    [InlineData("missing")]
    [InlineData("own")]
    [InlineData("denied")]
    public Task PermissionLevel_RequiresResourceFromAuthorizedTeam(string scenario) =>
        AssertResourceMutationAsync(scenario, false, (c, id) => c.UpdatePermissionLevel(_team.Slug, id, DrivePermissionLevel.Viewer));

    [HumansTheory]
    [InlineData("foreign")]
    [InlineData("missing")]
    [InlineData("own")]
    [InlineData("denied")]
    public Task RestrictInheritedAccess_RequiresResourceFromAuthorizedTeam(string scenario) =>
        AssertResourceMutationAsync(scenario, false, (c, id) => c.ToggleRestrictInheritedAccess(_team.Slug, id, false));

    [HumansTheory]
    [InlineData("foreign")]
    [InlineData("missing")]
    [InlineData("own")]
    [InlineData("denied")]
    public Task UnlinkResource_RequiresResourceFromAuthorizedTeam(string scenario) =>
        AssertResourceMutationAsync(scenario, false, (c, id) => c.UnlinkResource(_team.Slug, id));

    [HumansTheory]
    [InlineData("foreign")]
    [InlineData("missing")]
    [InlineData("own")]
    [InlineData("denied")]
    public Task SyncResource_RequiresResourceFromAuthorizedTeam(string scenario) =>
        AssertResourceMutationAsync(scenario, true, (c, id) => c.SyncResource(_team.Slug, id));

    private async Task AssertResourceMutationAsync(
        string scenario, bool isSync, Func<TeamResourcesController, Guid, Task<IActionResult>> submit)
    {
        var resourceId = Guid.NewGuid();
        Manages(_team.Id, !string.Equals(scenario, "denied", StringComparison.Ordinal));
        if (!string.Equals(scenario, "missing", StringComparison.Ordinal))
            _resources.GetResourceByIdAsync(resourceId, Arg.Any<CancellationToken>()).Returns(
                new GoogleResourceSnapshot(resourceId,
                    string.Equals(scenario, "foreign", StringComparison.Ordinal) ? Guid.NewGuid() : _team.Id,
                    "google-id", "Folder", GoogleResourceType.DriveFolder, null));
        _resources.SetRestrictInheritedAccessWithResultAsync(resourceId, false, CancellationToken.None)
            .Returns(GoogleMutationResult.Success());
        _sync.SyncSingleResourceAsync(resourceId, SyncAction.Execute, CancellationToken.None)
            .Returns(new ResourceSyncDiff { ResourceId = resourceId });
        var controller = BuildSut();

        var result = await submit(controller, resourceId);

        if (string.Equals(scenario, "denied", StringComparison.Ordinal)) Assert.IsType<ForbidResult>(result);
        else if (!string.Equals(scenario, "own", StringComparison.Ordinal)) Assert.IsType<NotFoundResult>(result);
        else Assert.IsType<RedirectToActionResult>(result);
        var mutationCalls = _resources.ReceivedCalls().Where(c => !IsRead(c.GetMethodInfo().Name)).ToList();
        if (string.Equals(scenario, "own", StringComparison.Ordinal))
        {
            if (isSync)
            {
                Assert.Single(_sync.ReceivedCalls());
                Assert.Empty(mutationCalls);
            }
            else
            {
                Assert.Single(mutationCalls);
                Assert.Empty(_sync.ReceivedCalls());
            }
        }
        else
        {
            Assert.Empty(mutationCalls);
            Assert.Empty(_sync.ReceivedCalls());
        }

    }

    [HumansTheory]
    [InlineData("index")]
    [InlineData("linkdrive")]
    [InlineData("linkgroup")]
    [InlineData("permission")]
    [InlineData("restriction")]
    [InlineData("unlink")]
    [InlineData("sync")]
    public async Task TeamResources_UnknownTeam_IsNotFound(string action)
    {
        var controller = BuildSut();

        var result = await ActAsync(controller, action, "no-such-team");

        result.Should().BeOfType<NotFoundResult>();
        _resources.ReceivedCalls().Should().BeEmpty();
        _sync.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("index")]
    [InlineData("linkdrive")]
    [InlineData("linkgroup")]
    public async Task TeamResources_NonManager_IsForbidden(string action)
    {
        Manages(_team.Id, false);
        var controller = BuildSut();

        var result = await ActAsync(controller, action, _team.Slug);

        result.Should().BeOfType<ForbidResult>();
        _resources.ReceivedCalls().Where(c => !IsRead(c.GetMethodInfo().Name)).Should().BeEmpty();
        await _resources.DidNotReceive().GetTeamResourcesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_AcceptsTeamGuidInTheSlugSlot()
    {
        _teams.GetTeamAsync(_team.Id, Arg.Any<CancellationToken>()).Returns(_team);
        var controller = BuildSut(RoleNames.Admin);

        var result = await controller.Index(_team.Id.ToString());

        result.Should().BeOfType<ViewResult>();
    }

    [HumansTheory]
    [InlineData(RoleNames.Admin)]
    [InlineData(TeamsRoles.TeamsAdmin)]
    public async Task TeamResources_TeamsAdmin_ManagesAnyTeam(string role)
    {
        var controller = BuildSut(role);

        var result = await controller.Index(_team.Slug);

        result.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<TeamResourcesViewModel>().Which.CanManage.Should().BeTrue();
        _permissions.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Board_ReadsAnyTeamsResources_ButChangesNothing()
    {
        Manages(_team.Id, false);

        var index = await BuildSut(RoleNames.Board).Index(_team.Slug);
        var link = await ActAsync(BuildSut(RoleNames.Board), "linkdrive", _team.Slug);

        index.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<TeamResourcesViewModel>().Which.CanManage.Should().BeFalse();
        link.Should().BeOfType<ForbidResult>();
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubTeam_IsGatedAtItsDepartment(bool departmentManager)
    {
        var departmentId = Guid.NewGuid();
        var subTeam = Team(Guid.NewGuid(), parentTeamId: departmentId) with { Slug = "sub-team" };
        _teams.GetTeamBySlugAsync(subTeam.Slug, Arg.Any<CancellationToken>()).Returns(subTeam);
        Manages(departmentId, departmentManager);
        Manages(subTeam.Id, true);
        var controller = BuildSut();

        var result = await controller.Index(subTeam.Slug);

        if (departmentManager) result.Should().BeOfType<ViewResult>();
        else result.Should().BeOfType<ForbidResult>();
        await _permissions.DidNotReceive().HasAsync(
            GooglePermissions.Manage, new Owner(TeamOwner.Kind, subTeam.Id), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    public async Task InheritedAccess_InvalidOrMissingChoice_DoesNotDispatch(bool allowed, bool invalidBinding, bool missingChoice)
    {
        var resourceId = Guid.NewGuid();
        _resources.GetResourceByIdAsync(resourceId, Arg.Any<CancellationToken>()).Returns(
            new GoogleResourceSnapshot(resourceId, _team.Id, "google-id", "Folder", GoogleResourceType.DriveFolder, null));
        Manages(_team.Id, allowed);
        _resources.SetRestrictInheritedAccessWithResultAsync(resourceId, false, CancellationToken.None)
            .Returns(GoogleMutationResult.Success());
        var controller = BuildSut();
        var http = controller.HttpContext;
        if (invalidBinding) controller.ModelState.AddModelError("restrict", "Not a boolean.");
        var registrations = new ServiceCollection().AddLogging();
        registrations.AddControllers();
        using var services = registrations.BuildServiceProvider();
        if (missingChoice)
        {
            http.RequestServices = services;
            var parameter = typeof(TeamResourcesController).GetMethod(nameof(TeamResourcesController.ToggleRestrictInheritedAccess))!.GetParameters()[2];
            var metadata = ((ModelMetadataProvider)services.GetRequiredService<IModelMetadataProvider>()).GetMetadataForParameter(parameter);
            var descriptor = new ControllerParameterDescriptor
            {
                Name = "restrict",
                ParameterType = parameter.ParameterType,
                ParameterInfo = parameter,
            };
            var binder = services.GetRequiredService<IModelBinderFactory>().CreateBinder(new ModelBinderFactoryContext
            {
                Metadata = metadata,
                CacheToken = parameter,
            });
            await services.GetRequiredService<ParameterBinder>().BindModelAsync(controller.ControllerContext, binder,
                new FormValueProvider(BindingSource.Form, new FormCollection(new Dictionary<string, StringValues>(StringComparer.Ordinal)), CultureInfo.InvariantCulture),
                descriptor, metadata, value: null);
        }

        var result = await controller.ToggleRestrictInheritedAccess(_team.Slug, resourceId, false);

        if (!allowed) Assert.IsType<ForbidResult>(result);
        else if (invalidBinding || missingChoice) Assert.IsType<BadRequestObjectResult>(result);
        else Assert.IsType<RedirectToActionResult>(result);
        if (!allowed || invalidBinding || missingChoice)
            await _resources.DidNotReceive().SetRestrictInheritedAccessWithResultAsync(
                Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        else await _resources.Received(1).SetRestrictInheritedAccessWithResultAsync(resourceId, false, CancellationToken.None);
    }

    private void Manages(Guid departmentId, bool manages) =>
        _permissions.HasAsync(GooglePermissions.Manage, new Owner(TeamOwner.Kind, departmentId),
            Arg.Any<CancellationToken>()).Returns(manages);

    private static bool IsRead(string methodName) =>
        methodName is nameof(ITeamResourceManagement.GetResourceByIdAsync)
            or nameof(ITeamResourceService.GetTeamResourcesAsync)
            or nameof(ITeamResourceManagement.GetServiceAccountEmailAsync);

    private static Task<IActionResult> ActAsync(TeamResourcesController controller, string action, string slug)
    {
        var resourceId = Guid.NewGuid();
        return action switch
        {
            "index" => controller.Index(slug),
            "linkdrive" => controller.LinkDriveResource(slug, new() { ResourceUrl = "https://drive.google.com/drive/folders/x" }),
            "linkgroup" => controller.LinkGroup(slug, new() { GroupEmail = "group@nobodies.team" }),
            "permission" => controller.UpdatePermissionLevel(slug, resourceId, DrivePermissionLevel.Viewer),
            "restriction" => controller.ToggleRestrictInheritedAccess(slug, resourceId, true),
            "unlink" => controller.UnlinkResource(slug, resourceId),
            _ => controller.SyncResource(slug, resourceId),
        };
    }

    private TeamResourcesController BuildSut(string? role = null)
    {
        var localizer = Substitute.For<IStringLocalizer<GoogleResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, _userId.ToString()) };
        if (role is not null) claims.Add(new Claim(ClaimTypes.Role, role));
        if (string.Equals(role, RoleNames.Admin, StringComparison.Ordinal))
            _roles.IsUserAdminAsync(_userId, Arg.Any<CancellationToken>()).Returns(true);
        if (string.Equals(role, TeamsRoles.TeamsAdmin, StringComparison.Ordinal))
            _roles.IsUserTeamsAdminAsync(_userId, Arg.Any<CancellationToken>()).Returns(true);
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        var authorization = new ServiceCollection()
            .AddLogging()
            .AddAuthorizationCore(options => options.AddPolicy(TeamsPolicies.Read,
                policy => policy.RequireRole(TeamsRoles.TeamsAdmin, RoleNames.Board, RoleNames.Admin)))
            .AddSingleton<IAuthorizationHandler>(new TeamResourceAuthorizationHandler(
                TestGoogleCaller.Create(Caller, _roles, _permissions, allowCoordinators: true)))
            .BuildServiceProvider()
            .GetRequiredService<IAuthorizationService>();
        return new TeamResourcesController(_users, _teams, _resources, authorization, _sync,
            NullLogger<TeamResourcesController>.Instance, localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>(),
        };
    }

    private static TeamInfo Team(Guid id, Guid? parentTeamId) =>
        new(id, "Team", null, "team", true, false, SystemTeamType.None,
            false, false, false, false, Instant.MinValue, [], ParentTeamId: parentTeamId);
}
