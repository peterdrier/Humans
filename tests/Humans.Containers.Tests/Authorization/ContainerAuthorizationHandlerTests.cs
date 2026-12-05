using System.Security.Claims;
using AwesomeAssertions;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Contracts;
using Humans.Containers.Authorization;
using Humans.Containers.Contracts;
using Humans.Base.Enums;
using Humans.Settings.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using NodaTime;
using NSubstitute;
using Xunit;
using Humans.Users.Contracts;

namespace Humans.Containers.Tests.Authorization;

public sealed class ContainerAuthorizationHandlerTests
{
    private static readonly Guid CampId = Guid.NewGuid();
    private static readonly Guid LeadUserId = Guid.NewGuid();
    private static readonly Guid ActiveEventId = Guid.NewGuid();
    private static readonly Guid OtherEventId = Guid.NewGuid();

    private readonly ICampService _campService = Substitute.For<ICampService>();
    private readonly ICityPlanningService _cityPlanningService = Substitute.For<ICityPlanningService>();
    private readonly ISettingsService _settings = Substitute.For<ISettingsService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ContainerAuthorizationHandler _handler;

    public ContainerAuthorizationHandlerTests()
    {
        _users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], profile: null));
        _settings.GetActiveEventSettings().Returns(ActiveEvent());
        _handler = new ContainerAuthorizationHandler(_campService, _cityPlanningService, _settings, _users);
        _cityPlanningService.IsCityPlanningTeamMemberAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(false);
    }

    [HumansFact]
    public async Task Place_CampLead_UsesTheActiveEvent()
    {
        _cityPlanningService.IsContainerPlacementOpenAsync(ActiveEventId, Arg.Any<CancellationToken>()).Returns(true);
        _campService.GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>())
            .Returns([CreateCampInfo(ActiveEventId, isLead: true)]);

        var result = await EvaluateAsync(
            CreateUserWithId(LeadUserId),
            ContainerOperationRequirement.Place);

        result.Should().BeTrue();
        await _campService.Received(1).GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Place_CampLead_DeniesWhenContainerPlacementIsClosed()
    {
        _cityPlanningService.IsContainerPlacementOpenAsync(ActiveEventId, Arg.Any<CancellationToken>()).Returns(false);
        _campService.GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>())
            .Returns([CreateCampInfo(ActiveEventId, isLead: true)]);

        var result = await EvaluateAsync(
            CreateUserWithId(LeadUserId),
            ContainerOperationRequirement.Place);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Manage_CampLead_AllowedEvenWhenPlacementIsClosed()
    {
        // Container CRUD (Manage) is not phase-gated; only Place is.
        _cityPlanningService.IsContainerPlacementOpenAsync(ActiveEventId, Arg.Any<CancellationToken>()).Returns(false);
        _campService.GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>())
            .Returns([CreateCampInfo(ActiveEventId, isLead: true)]);

        var result = await EvaluateAsync(
            CreateUserWithId(LeadUserId),
            ContainerOperationRequirement.Manage);

        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Manage_LeadOfAnotherCamp_Denied()
    {
        _cityPlanningService.IsContainerPlacementOpenAsync(ActiveEventId, Arg.Any<CancellationToken>()).Returns(true);
        _campService.GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>())
            .Returns([CreateCampInfo(ActiveEventId, isLead: false)]);

        var result = await EvaluateAsync(
            CreateUserWithId(LeadUserId),
            ContainerOperationRequirement.Manage);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Manage_CampAdmin_AllowedWithoutCampLookup()
    {
        var admin = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, CampsRoles.CampsAdmin)
        ], "TestAuth"));

        var result = await EvaluateAsync(admin, ContainerOperationRequirement.Manage);

        result.Should().BeTrue();
        await _campService.DidNotReceive().GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Manage_CityPlanningTeamMember_AllowedWithoutLeadCheck()
    {
        _cityPlanningService.IsCityPlanningTeamMemberAsync(LeadUserId, Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await EvaluateAsync(
            CreateUserWithId(LeadUserId),
            ContainerOperationRequirement.Manage);

        result.Should().BeTrue();
        await _campService.DidNotReceive().GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Place_MapAdmin_AllowedWhilePlacementIsClosed(bool campAdmin)
    {
        _cityPlanningService.IsContainerPlacementOpenAsync(ActiveEventId, Arg.Any<CancellationToken>()).Returns(false);
        var user = campAdmin
            ? new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Role, CampsRoles.CampsAdmin)
            ], "TestAuth"))
            : CreateUserWithId(LeadUserId);
        _cityPlanningService.IsCityPlanningTeamMemberAsync(LeadUserId, Arg.Any<CancellationToken>())
            .Returns(!campAdmin);

        var result = await EvaluateAsync(user, ContainerOperationRequirement.Place, ActiveEventId);

        result.Should().BeTrue();
        await _campService.DidNotReceive().GetCampsForEventAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task Place_ExplicitEvent_UsesThatEventsPhase(bool open, bool lead, bool allowed)
    {
        _cityPlanningService.IsContainerPlacementOpenAsync(ActiveEventId, Arg.Any<CancellationToken>()).Returns(true);
        _cityPlanningService.IsContainerPlacementOpenAsync(OtherEventId, Arg.Any<CancellationToken>()).Returns(open);
        _campService.GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>())
            .Returns([CreateCampInfo(ActiveEventId, true)]);
        _campService.GetCampsForEventAsync(OtherEventId, Arg.Any<CancellationToken>())
            .Returns([CreateCampInfo(OtherEventId, lead)]);

        var result = await EvaluateAsync(CreateUserWithId(LeadUserId), ContainerOperationRequirement.Place, OtherEventId);

        result.Should().Be(allowed);
        // Settings for a request-supplied event are read (and so created) only for its camp lead.
        await _cityPlanningService.Received(lead ? 1 : 0).IsContainerPlacementOpenAsync(OtherEventId, Arg.Any<CancellationToken>());
        await _campService.DidNotReceive().GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MembershipAccess_UsesResolvedAccount(bool teamMember)
    {
        var cookieId = Guid.NewGuid();
        _users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = LeadUserId }, [], [], profile: null));
        _cityPlanningService.IsCityPlanningTeamMemberAsync(LeadUserId, Arg.Any<CancellationToken>())
            .Returns(teamMember);
        _cityPlanningService.IsContainerPlacementOpenAsync(ActiveEventId, Arg.Any<CancellationToken>()).Returns(true);
        _campService.GetCampsForEventAsync(ActiveEventId, Arg.Any<CancellationToken>())
            .Returns([CreateCampInfo(ActiveEventId, true)]);

        var allowed = await EvaluateAsync(CreateUserWithId(cookieId), ContainerOperationRequirement.Place, ActiveEventId);

        allowed.Should().BeTrue();
    }

    [HumansFact]
    public async Task MembershipAccess_MissingAccountIsDeniedBeforeMembershipReads()
    {
        _users.GetUserInfoAsync(LeadUserId, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);
        _cityPlanningService.IsCityPlanningTeamMemberAsync(LeadUserId, Arg.Any<CancellationToken>()).Returns(true);

        var allowed = await EvaluateAsync(CreateUserWithId(LeadUserId), ContainerOperationRequirement.Place, ActiveEventId);

        allowed.Should().BeFalse();
        _cityPlanningService.ReceivedCalls().Should().BeEmpty();
        _campService.ReceivedCalls().Should().BeEmpty();
    }

    private async Task<bool> EvaluateAsync(ClaimsPrincipal user, ContainerOperationRequirement requirement, Guid? eventId = null)
    {
        var context = new AuthorizationHandlerContext(
            [requirement],
            user,
            new ContainerAuthorizationTarget(CampId) { EventSettingsId = eventId });

        await _handler.HandleAsync(context);
        return context.HasSucceeded;
    }

    private static EventSettingsInfo ActiveEvent(int year = 2027) => new(
        Id: ActiveEventId, EventName: "Test", Year: year, TimeZoneId: "Europe/Madrid",
        GateOpeningDate: new LocalDate(year, 7, 1), BuildStartOffset: -14, EventEndOffset: 6, StrikeEndOffset: 9,
        EarlyEntryCapacity: new Dictionary<int, int>(), BarriosEarlyEntryAllocation: null, EarlyEntryClose: null);

    private static CampInfo CreateCampInfo(Guid eventId, bool isLead) =>
        new(
            CampId,
            Slug: "lead-camp",
            ContactEmail: "camp@example.com",
            ContactPhone: string.Empty,
            IsSwissCamp: false,
            TimesAtNowhere: 0,
            Seasons:
            [
                new CampSeasonInfo(
                    Guid.NewGuid(),
                    CampId,
                    eventId == ActiveEventId ? 2027 : 2026,
                    null,
                    "Lead Camp",
                    string.Empty,
                    string.Empty,
                    [],
                    CampSeasonStatus.Active,
                    YesNoMaybe.Yes,
                    YesNoMaybe.No,
                    AdultPlayspacePolicy.No,
                    MemberCount: 0,
                    SoundZone: null,
                    SpaceRequirement: null,
                    ElectricalGrid: null,
                    EeSlotCount: 0,
                    EeGrantedCount: null,
                    JoinedMemberCount: null)
                {
                    LeadUserIds = isLead ? [LeadUserId] : [],
                    EventSettingsId = eventId
                }
            ]);

    private static ClaimsPrincipal CreateUserWithId(Guid userId) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, "lead@example.com")
        ], "TestAuth"));
}
