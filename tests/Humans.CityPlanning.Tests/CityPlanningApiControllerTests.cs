using Humans.Containers;
using Humans.Base;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authorization;
using Humans.Base.Extensions;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Contracts;
using Humans.CityPlanning.Controllers;
using Humans.CityPlanning.Data;
using Humans.CityPlanning.Services;
using Humans.Containers.Contracts;
using Humans.Teams.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NodaTime;
using Xunit;

namespace Humans.CityPlanning.Tests;

/// <summary>
/// Pins the map-admin gate on restore and export, team members included (health.md
/// invariant 6), and the save-then-broadcast contract (invariant 8) at the API surface the map JavaScript calls.
/// </summary>
public sealed class CityPlanningApiControllerTests : CityPlanningTestBase
{
    private readonly IContainerService _containers = Substitute.For<IContainerService>();
    private IStringLocalizer<ContainersResource> _containersLocalizer = Substitute.For<IStringLocalizer<ContainersResource>>();
    private IAuthorizationService _authorization;
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ICampService _campService = Substitute.For<ICampService>();
    private readonly ITeamService _teamService = Substitute.For<ITeamService>();
    private readonly ILogger<CityPlanningApiController> _logger = Substitute.For<ILogger<CityPlanningApiController>>();
    private readonly IClientProxy _allClients = Substitute.For<IClientProxy>();
    private readonly ISettingsService _settings = ActiveEvent(2026);
    private CityPlanningService _service;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _campSeasonId = Guid.NewGuid();
    private static readonly Guid Event2026 = EventIdOf(2026);

    public CityPlanningApiControllerTests()
    {
        _users.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = _userId }, [], [], profile: null));
        _campService.GetCampSeasonByIdAsync(_campSeasonId, Arg.Any<CancellationToken>())
            .Returns(new CampSeasonInfo(_campSeasonId, Guid.NewGuid(), 2026, null, "Camp", "", "",
                [], CampSeasonStatus.Pending, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
                0, null, null, null, 0, null, null)
            { EventSettingsId = Event2026 });
        _campService.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new CampSettingsInfo(2026, []));
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, TeamInfo>());

        _service = new CityPlanningService(
            new CityPlanningRepository(CityPlanningDbFactory), Clock,
            Options.Create(new CityPlanningOptions { CityPlanningTeamSlug = "city-planning" }),
            _campService, _teamService, Substitute.For<IUserService>(), Substitute.For<IAuditLogService>(), _settings, _containers);
        _authorization = MapAdminAuthorization(_service);
    }

    private CityPlanningApiController CreateController(params string[] roles)
    {
        var hubClients = Substitute.For<IHubClients>();
        hubClients.All.Returns(_allClients);
        var hubContext = Substitute.For<IHubContext<CityPlanningHub>>();
        hubContext.Clients.Returns(hubClients);

        var claims = roles.Select(r => new Claim(ClaimTypes.Role, r))
            .Append(new Claim(ClaimTypes.NameIdentifier, _userId.ToString()));
        var controller = new CityPlanningApiController(
            _service, _campService, _containers, _containersLocalizer,
            _authorization, hubContext, _users,
            _logger)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test")),
                },
            },
        };
        return controller;
    }

    [HumansFact]
    public void PolygonNoteLengthValidation_UsesLocalizedFeedback()
    {
        using var cultureScope = new CultureScope("en");
        var registrations = new ServiceCollection().AddLogging().AddLocalization();
        registrations.AddControllers().AddDataAnnotationsLocalization(options =>
            options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResource)));
        using var services = registrations.BuildServiceProvider();
        var validator = services.GetRequiredService<IObjectModelValidator>();
        var shared = services.GetRequiredService<IStringLocalizer<SharedResource>>();
        var expected = shared["Validation_MaxLength", "Note", 512];
        expected.ResourceNotFound.Should().BeFalse();

        foreach (var length in new[] { 512, 513 })
        {
            var context = new ActionContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
            validator.Validate(context, null, "", new SaveCampPolygonRequest(Square, 10, new string('x', length)));
            if (length == 512)
                context.ModelState.IsValid.Should().BeTrue();
            else
                context.ModelState["Note"]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(expected.Value);
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolygonWrites_UseResolvedAccountForHistory(bool restore)
    {
        var survivorId = Guid.NewGuid();
        _users.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = survivorId }, [], [], profile: null));
        Guid historyId = default;
        if (restore)
        {
            await _service.SaveCampPolygonAsync(_campSeasonId, Square, 10, Guid.NewGuid());
            historyId = (await CityPlanningDb.CampPolygonHistories.SingleAsync()).Id;
        }
        var controller = CreateController(RoleNames.Admin);

        var result = restore
            ? await controller.RestoreCampPolygon(_campSeasonId, historyId)
            : await controller.SaveCampPolygon(_campSeasonId, new SaveCampPolygonRequest(Square, 10));

        result.Should().BeOfType<OkObjectResult>();
        (await CityPlanningDb.CampPolygonHistories.Where(h => h.Id != historyId).SingleAsync())
            .ModifiedByUserId.Should().Be(survivorId);
        await _users.Received().GetUserInfoAsync(_userId);
    }

    public enum ContainerPlacementWrite
    {
        SavePlacement,
        UpdatePlacementNotes,
        ClearPlacement
    }

    [HumansTheory]
    [InlineData(ContainerPlacementWrite.SavePlacement)]
    [InlineData(ContainerPlacementWrite.UpdatePlacementNotes)]
    [InlineData(ContainerPlacementWrite.ClearPlacement)]
    public async Task ContainerWrites_UseResolvedAccountForActor(ContainerPlacementWrite operation)
    {
        var survivorId = Guid.NewGuid();
        _users.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = survivorId }, [], [], profile: null));
        var id = Guid.NewGuid();
        _containers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(
            new ContainerDto(id, Guid.NewGuid(), "Container", null, []));
        _authorization = Substitute.For<IAuthorizationService>();
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        _containers.SavePlacementAsync(id, Event2026, "{}", Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new ContainerMutationResult<ContainerPlacementDto>(null, "invalid"));
        _containers.UpdatePlacementNotesAsync(id, Event2026, null, null, false, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new ContainerMutationResult<ContainerPlacementDto>(null, "invalid"));
        _containersLocalizer["invalid", Arg.Any<object[]>()].Returns(new LocalizedString("invalid", "invalid"));
        var controller = CreateController();

        if (operation == ContainerPlacementWrite.SavePlacement)
        {
            await controller.SaveContainerPlacement(id, Event2026, new SaveContainerPlacementRequest("{}"));
            await _containers.Received(1).SavePlacementAsync(id, Event2026, "{}", survivorId);
        }
        else if (operation == ContainerPlacementWrite.UpdatePlacementNotes)
        {
            await controller.UpdateContainerPlacementNotes(id, Event2026, new UpdateContainerPlacementNotesRequest());
            await _containers.Received(1).UpdatePlacementNotesAsync(id, Event2026, null, null, false, survivorId);
        }
        else
        {
            await controller.ClearContainerPlacement(id, Event2026);
            await _containers.Received(1).ClearPlacementAsync(id, Event2026, survivorId);
        }
    }

    [HumansFact]
    public async Task ContainerExport_UsesResolvedAccountForCampLeadership()
    {
        var survivorId = Guid.NewGuid();
        _users.GetUserInfoAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = survivorId }, [], [], profile: null));
        var campId = Guid.NewGuid();
        var season = new CampSeasonInfo(_campSeasonId, campId, 2026, null, "Camp", "", "",
            [], CampSeasonStatus.Pending, YesNoMaybe.No, YesNoMaybe.No, AdultPlayspacePolicy.No,
            0, null, null, null, 0, null, null)
        { LeadUserIds = [survivorId], EventSettingsId = Event2026 };
        _campService.GetCampsForEventAsync(Event2026, Arg.Any<CancellationToken>())
            .Returns([new CampInfo(campId, "camp", "", "", false, 0, [season])]);
        _containers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        _containers.GetPlacementsForEventAsync(Event2026, Arg.Any<CancellationToken>()).Returns([]);

        var result = await CreateController().ExportContainersGeoJson(Event2026);

        result.Should().BeOfType<FileContentResult>();
    }

    [HumansTheory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ContainerExport_Caller_GetsOnlyOwnCamps(bool isAdmin, bool isLead)
    {
        var camps = Enumerable.Range(0, 4).Select(index =>
        {
            var campId = Guid.NewGuid();
            var season = new CampSeasonInfo(Guid.NewGuid(), campId, index == 3 ? 2025 : 2026,
                null, "Camp", "", "", [], CampSeasonStatus.Pending, YesNoMaybe.No, YesNoMaybe.No,
                AdultPlayspacePolicy.No, 0, null, null, null, 0, null, null)
            { LeadUserIds = isLead && index != 2 ? [_userId] : [], EventSettingsId = index == 3 ? EventIdOf(2025) : Event2026 };
            return new CampInfo(campId, $"camp-{index}", "", "", false, 0, [season]);
        }).ToArray();
        _campService.GetCampsForEventAsync(Event2026, Arg.Any<CancellationToken>()).Returns(camps);
        var containers = camps.Select(camp => new ContainerDto(Guid.NewGuid(), camp.Id, camp.Slug,
            null, [])).ToArray();
        _containers.GetAllAsync(Arg.Any<CancellationToken>()).Returns(containers);
        _containers.GetPlacementsForEventAsync(Event2026, Arg.Any<CancellationToken>()).Returns(
            containers.Select(container => new ContainerPlacementDto(container.Id, Event2026,
                "{\"type\":\"Feature\",\"geometry\":null,\"properties\":{}}", null, null, null,
                Instant.MinValue)).ToArray());

        var result = await CreateController(isAdmin ? [CampsRoles.CampsAdmin] : [])
            .ExportContainersGeoJson(Event2026);

        if (!isAdmin && !isLead)
        {
            result.Should().BeOfType<ForbidResult>();
            await _containers.DidNotReceiveWithAnyArgs().GetAllAsync();
            await _containers.DidNotReceiveWithAnyArgs().GetPlacementsForEventAsync(default);
            return;
        }

        var file = result.Should().BeOfType<FileContentResult>().Which;
        using var json = System.Text.Json.JsonDocument.Parse(file.FileContents);
        var exportedIds = json.RootElement.GetProperty("features").EnumerateArray()
            .Select(feature => feature.GetProperty("properties").GetProperty("containerId").GetGuid());
        exportedIds.Should().BeEquivalentTo((isAdmin ? containers : containers.Take(2)).Select(container => container.Id));
    }

    [HumansFact]
    public async Task InvalidContainerPlacement_ReturnsTheOwnersLocalizedError()
    {
        using var cultureScope = new CultureScope("en");
        using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        _containersLocalizer = services.GetRequiredService<IStringLocalizer<ContainersResource>>();
        _authorization = Substitute.For<IAuthorizationService>();
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var id = Guid.NewGuid();
        _containers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(
            new ContainerDto(id, Guid.NewGuid(), "Container", null, []));
        _containers.SavePlacementAsync(id, Event2026, "{}", _userId, Arg.Any<CancellationToken>())
            .Returns(new ContainerMutationResult<ContainerPlacementDto>(null, "Containers_Error_InvalidPlacementGeoJson"));

        var result = await CreateController().SaveContainerPlacement(
            id, Event2026, new SaveContainerPlacementRequest("{}"));

        result.Should().BeOfType<UnprocessableEntityObjectResult>().Which.Value.Should().Be("Invalid container placement GeoJSON.");
    }

    [HumansTheory]
    [InlineData("Database unavailable")]
    [InlineData("Invalid container placement GeoJSON.")]
    public async Task SaveContainerPlacement_UnexpectedFailure_Propagates(string diagnostic)
    {
        _authorization = Substitute.For<IAuthorizationService>();
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var id = Guid.NewGuid();
        _containers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(
            new ContainerDto(id, Guid.NewGuid(), "Container", null, []));
        _containers.SavePlacementAsync(id, Event2026, "{}", _userId, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException(diagnostic));

        var act = () => CreateController().SaveContainerPlacement(
            id, Event2026, new SaveContainerPlacementRequest("{}"));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(diagnostic);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    public async Task PlacementNotes_FormatsOnlyOwnerRefusals(bool dependencyFailure, bool overlongNotes = false)
    {
        using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        _containersLocalizer = services.GetRequiredService<IStringLocalizer<ContainersResource>>();
        _authorization = Substitute.For<IAuthorizationService>();
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var id = Guid.NewGuid();
        _containers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(
            new ContainerDto(id, Guid.NewGuid(), "Container", null, []));
        var notes = overlongNotes ? new string('x', 5001) : null;
        var key = overlongNotes ? "Containers_Error_PlacementNotesLength" : "Containers_Error_PlacementNotFound";
        object[] args = overlongNotes ? [5000] : [];
        var operation = _containers.UpdatePlacementNotesAsync(id, Event2026, notes, null, false, _userId, Arg.Any<CancellationToken>());
        if (dependencyFailure)
            operation.ThrowsAsync(new InvalidOperationException("Private database diagnostic"));
        else
            operation.Returns(new ContainerMutationResult<ContainerPlacementDto>(null, key, args));

        var act = () => CreateController().UpdateContainerPlacementNotes(
            id, Event2026, new UpdateContainerPlacementNotesRequest { PlacementNotes = notes });

        if (dependencyFailure)
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Private database diagnostic");
        else
            (await act()).Should().BeOfType<UnprocessableEntityObjectResult>().Which.Value.Should()
                .Be(_containersLocalizer[key, args].Value);
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ContainerPlacementMutations_Denied_WriteNothing(int operation)
    {
        var id = Guid.NewGuid();
        var eventId = EventIdOf(2025);
        _containers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(
            new ContainerDto(id, Guid.NewGuid(), "Container", null, []));
        _authorization = Substitute.For<IAuthorizationService>();
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(call => call.ArgAt<object>(1) is ContainerAuthorizationTarget t && t.EventSettingsId == eventId
                ? AuthorizationResult.Failed() : AuthorizationResult.Success());
        var controller = CreateController();

        var result = operation switch
        {
            0 => await controller.SaveContainerPlacement(id, eventId, new SaveContainerPlacementRequest("{}")),
            1 => await controller.UpdateContainerPlacementNotes(id, eventId, new UpdateContainerPlacementNotesRequest()),
            _ => await controller.ClearContainerPlacement(id, eventId),
        };

        result.Should().BeOfType<ForbidResult>();
        _containers.ReceivedCalls().Should().ContainSingle();
    }

    [HumansFact]
    public async Task GetContainers_CanEdit_FollowsPlaceRequirement()
    {
        var eventId = EventIdOf(2025);
        var editableCampId = Guid.NewGuid();
        var editable = new ContainerDto(Guid.NewGuid(), editableCampId, "Mine", null, []);
        var other = new ContainerDto(Guid.NewGuid(), Guid.NewGuid(), "Theirs", null, []);
        _containers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([editable, other]);
        _containers.GetPlacementsForEventAsync(eventId, Arg.Any<CancellationToken>()).Returns([]);
        _campService.GetCampsForEventAsync(eventId, Arg.Any<CancellationToken>()).Returns([]);
        _authorization = Substitute.For<IAuthorizationService>();
        _authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(call => call.ArgAt<object>(1) is ContainerAuthorizationTarget target && target.EventSettingsId == eventId
                && target.CampId == editableCampId
                && call.ArgAt<IEnumerable<IAuthorizationRequirement>>(2).Single() == ContainerOperationRequirement.Place
                    ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        var result = await CreateController().GetContainers(eventId);

        var rows = result.Should().BeOfType<OkObjectResult>().Which.Value
            .Should().BeAssignableTo<IEnumerable<ContainerWithPlacementApiDto>>().Subject.ToList();
        rows.Single(r => r.Id == editable.Id).CanEdit.Should().BeTrue();
        rows.Single(r => r.Id == other.Id).CanEdit.Should().BeFalse();
    }

    private const string Square = """{"type":"Polygon","coordinates":[[[0,0],[0,1],[1,1],[0,0]]]}""";

    [HumansFact]
    public async Task RestoreCampPolygon_NotMapAdmin_IsForbidden()
    {
        await _service.SaveCampPolygonAsync(_campSeasonId, Square, 10, Guid.NewGuid());
        var historyId = (await CityPlanningDb.CampPolygonHistories.SingleAsync()).Id;

        var result = await CreateController().RestoreCampPolygon(_campSeasonId, historyId);

        result.Should().BeOfType<ForbidResult>();
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(1);
    }

    [HumansFact]
    public async Task RestoreCampPolygon_TeamMemberNoRole_Restores()
    {
        var teamId = Guid.NewGuid();
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>
        {
            [teamId] = new(
                teamId, "City Planning", null, "city-planning",
                IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
                RequiresApproval: false, IsPublicPage: false, IsHidden: false,
                IsPromotedToDirectory: false, CreatedAt: Instant.MinValue,
                Members: [new(Guid.NewGuid(), _userId, string.Empty, null, TeamMemberRole.Member, Instant.MinValue)]),
        });
        await _service.SaveCampPolygonAsync(_campSeasonId, Square, 10, Guid.NewGuid());
        var historyId = (await CityPlanningDb.CampPolygonHistories.SingleAsync()).Id;

        var result = await CreateController().RestoreCampPolygon(_campSeasonId, historyId);

        result.Should().BeOfType<OkObjectResult>();
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(2);
    }

    [HumansFact]
    public async Task RestoreCampPolygon_OtherSeasonHistory_IsNotFound()
    {
        _teamService.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, TeamInfo>
        {
            [Guid.NewGuid()] = new(
                Guid.NewGuid(), "City Planning", null, "city-planning",
                IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
                RequiresApproval: false, IsPublicPage: false, IsHidden: false,
                IsPromotedToDirectory: false, CreatedAt: Instant.MinValue,
                Members: [new(Guid.NewGuid(), _userId, string.Empty, null, TeamMemberRole.Member, Instant.MinValue)]),
        });
        var otherSeason = (await _campService.GetCampSeasonByIdAsync(_campSeasonId))! with { Id = Guid.NewGuid() };
        _campService.GetCampSeasonByIdAsync(otherSeason.Id, Arg.Any<CancellationToken>()).Returns(otherSeason);
        await _service.SaveCampPolygonAsync(otherSeason.Id, Square, 10, Guid.NewGuid());
        var otherSeasonHistoryId = (await CityPlanningDb.CampPolygonHistories.SingleAsync()).Id;

        var result = await CreateController().RestoreCampPolygon(_campSeasonId, otherSeasonHistoryId);

        result.Should().BeOfType<NotFoundResult>();
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(1);
    }

    [HumansFact]
    public async Task GetState_NoSettingsRow_ReturnsOk()
    {
        _campService.GetCampsForEventAsync(Event2026, Arg.Any<CancellationToken>()).Returns(Array.Empty<CampInfo>());

        var result = await CreateController().GetState();

        result.Should().BeOfType<OkObjectResult>();
        (await CityPlanningDb.CityPlanningSettings.AsNoTracking().CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task GetState_NoActiveEvent_IsNotFound()
    {
        _settings.GetActiveEventSettings().Returns((EventSettingsInfo?)null);

        var result = await CreateController().GetState();

        result.Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task ExportGeoJson_NotMapAdmin_IsForbidden()
    {
        var result = await CreateController().ExportGeoJson(null);

        result.Should().BeOfType<ForbidResult>();
    }

    [HumansFact]
    public async Task SaveCampPolygon_MayNotEdit_IsForbidden()
    {

        var result = await CreateController().SaveCampPolygon(
            _campSeasonId, new SaveCampPolygonRequest(Square, 10));

        result.Should().BeOfType<ForbidResult>();
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(0);
        _allClients.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SaveCampPolygon_Saved_BroadcastsShape()
    {

        var result = await CreateController(CampsRoles.CampsAdmin).SaveCampPolygon(
            _campSeasonId, new SaveCampPolygonRequest(Square, 10));

        result.Should().BeOfType<OkObjectResult>();
        await _allClients.Received(1).SendCoreAsync(
            "CampPolygonUpdated",
            Arg.Is<object?[]>(a => (Guid)a[0]! == _campSeasonId && (string)a[1]! == Square),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("not json")]
    [InlineData("""{"type":"Point","coordinates":[0,0]}""")]
    [InlineData("""{"type":"Polygon","coordinates":[[]]}""")]
    public async Task SaveCampPolygon_InvalidGeoJson_IsBadRequest(string geoJson)
    {
        var result = await CreateController(CampsRoles.CampsAdmin).SaveCampPolygon(
            _campSeasonId, new SaveCampPolygonRequest(geoJson, 10));

        result.Should().BeOfType<BadRequestResult>();
        (await CityPlanningDb.CampPolygons.CountAsync()).Should().Be(0);
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(0);
        _allClients.ReceivedCalls().Should().BeEmpty();
        var warning = _logger.ReceivedCalls().Single(c => string.Equals(c.GetMethodInfo().Name, "Log", StringComparison.Ordinal));
        warning.GetArguments()[0].Should().Be(LogLevel.Warning);
        warning.GetArguments()[3].Should().BeNull();
        warning.GetArguments()[2]!.ToString().Should().Contain(_campSeasonId.ToString()).And.Contain("Invalid GeoJSON.");
    }

    [HumansFact]
    public async Task SaveCampPolygon_NegativeArea_IsBadRequest()
    {
        var result = await CreateController(CampsRoles.CampsAdmin).SaveCampPolygon(
            _campSeasonId, new SaveCampPolygonRequest(Square, -1));

        result.Should().BeOfType<BadRequestResult>();
        (await CityPlanningDb.CampPolygons.CountAsync()).Should().Be(0);
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(0);
        _allClients.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RestoreCampPolygon_NegativeHistoricArea_IsBadRequest()
    {
        var history = new Domain.CampPolygonHistory
        {
            CampSeasonId = _campSeasonId,
            GeoJson = Square,
            AreaSqm = -1,
            ModifiedByUserId = _userId,
            ModifiedAt = Clock.GetCurrentInstant(),
        };
        CityPlanningDb.CampPolygonHistories.Add(history);
        await CityPlanningDb.SaveChangesAsync();

        var result = await CreateController(RoleNames.Admin).RestoreCampPolygon(_campSeasonId, history.Id);

        result.Should().BeOfType<BadRequestResult>();
        (await CityPlanningDb.CampPolygons.CountAsync()).Should().Be(0);
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(1);
        _allClients.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SaveCampPolygon_BroadcastFails_SaveStands()
    {
        _allClients.SendCoreAsync(default!, default!)
            .ThrowsAsyncForAnyArgs(new InvalidOperationException("hub down"));

        var result = await CreateController(CampsRoles.CampsAdmin).SaveCampPolygon(
            _campSeasonId, new SaveCampPolygonRequest(Square, 10));

        result.Should().BeOfType<OkObjectResult>();
        (await CityPlanningDb.CampPolygons.SingleAsync()).GeoJson.Should().Be(Square);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolygonWrite_MissingCampSeason_RefusesWithoutWritingOrBroadcasting(bool restore)
    {
        Guid historyId = default;
        if (restore)
        {
            await _service.SaveCampPolygonAsync(_campSeasonId, Square, 10, _userId);
            historyId = (await CityPlanningDb.CampPolygonHistories.SingleAsync()).Id;
        }
        _campService.GetCampSeasonByIdAsync(_campSeasonId, Arg.Any<CancellationToken>())
            .Returns((CampSeasonInfo?)null);
        var controller = CreateController(CampsRoles.CampsAdmin);

        var result = restore
            ? await controller.RestoreCampPolygon(_campSeasonId, historyId)
            : await controller.SaveCampPolygon(_campSeasonId, new SaveCampPolygonRequest(Square, 10));

        result.Should().BeOfType<BadRequestResult>();
        (await CityPlanningDb.CampPolygons.CountAsync()).Should().Be(restore ? 1 : 0);
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(restore ? 1 : 0);
        await _allClients.DidNotReceiveWithAnyArgs().SendCoreAsync(default!, default!);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolygonWrite_BroadcastPreparationFailure_ReturnsSavedResult(bool restore)
    {
        Guid historyId = default;
        if (restore)
        {
            await _service.SaveCampPolygonAsync(_campSeasonId, Square, 10, _userId);
            historyId = (await CityPlanningDb.CampPolygonHistories.SingleAsync()).Id;
        }
        var season = await _campService.GetCampSeasonByIdAsync(_campSeasonId);
        _campService.GetCampSeasonByIdAsync(_campSeasonId, Arg.Any<CancellationToken>())
            .Returns(_ => season, _ => throw new IOException("Camp directory unavailable"));
        var controller = CreateController(CampsRoles.CampsAdmin);

        var result = restore
            ? await controller.RestoreCampPolygon(_campSeasonId, historyId)
            : await controller.SaveCampPolygon(_campSeasonId, new SaveCampPolygonRequest(Square, 10));

        result.Should().BeOfType<OkObjectResult>();
        (await CityPlanningDb.CampPolygons.SingleAsync()).GeoJson.Should().Be(Square);
        (await CityPlanningDb.CampPolygonHistories.CountAsync()).Should().Be(restore ? 2 : 1);
        await _allClients.DidNotReceive().SendCoreAsync(
            Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolygonWrite_DependencyArgumentFailure_PropagatesWithoutBadRequest(bool restore)
    {
        var repo = Substitute.For<ICityPlanningRepository>();
        var failure = new ArgumentException("Private persistence failure", nameof(restore));
        repo.SavePolygonAsync(default, default!, default, default, default!, default)
            .ThrowsAsyncForAnyArgs(failure);
        repo.GetHistoryEntryAsync(default, default).ThrowsAsyncForAnyArgs(failure);
        _service = new CityPlanningService(repo, Clock,
            Options.Create(new CityPlanningOptions { CityPlanningTeamSlug = "city-planning" }),
            _campService, _teamService, Substitute.For<IUserService>(), Substitute.For<IAuditLogService>(), _settings, _containers);
        var controller = CreateController(CampsRoles.CampsAdmin);
        Func<Task> act = async () =>
        {
            if (restore)
                await controller.RestoreCampPolygon(_campSeasonId, Guid.NewGuid());
            else
                await controller.SaveCampPolygon(_campSeasonId, new SaveCampPolygonRequest(Square, 10));
        };

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Should().BeSameAs(failure);
        _logger.ReceivedCalls().Should().BeEmpty();
        await _allClients.DidNotReceiveWithAnyArgs().SendCoreAsync(default!, default!);
    }
}
