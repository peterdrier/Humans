using Humans.Users.Contracts;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Teams.Contracts;
using Humans.Teams.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;

namespace Humans.Teams.Tests.Services;

public sealed class TeamsNotificationMetersTests : IDisposable
{
    private readonly ITeamManagementService _teams = Substitute.For<ITeamManagementService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly ServiceProvider _localization = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
    private readonly TeamsNotificationMeters _sut;

    private readonly IUserService _users = Substitute.For<IUserService>();

    public TeamsNotificationMetersTests()
    {
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<IEnumerable<Guid>>().ToDictionary(id => id, id => UserFixtures.MakeUserInfo(id) with { State = UserState.Active }));
        _sut = new TeamsNotificationMeters(_teams, _localization.GetRequiredService<IStringLocalizer<TeamsResource>>(), _roles, _users);
    }

    public void Dispose() => _localization.Dispose();

    [HumansFact]
    public async Task GetMeters_UnownedRequests_AdminReceivesWorkOnly()
    {
        var teams = Teams(3, 4);
        SetRequests(teams);
        var meters = await _sut.GetMetersAsync(Viewer(RoleNames.Admin));
        meters.Sum(meter => meter.Count).Should().Be(7);
        meters.Should().OnlyContain(meter => meter.PromptKeys.Count == 0);
        meters.Should().OnlyContain(meter => meter.ActionUrl == "/Teams/t/Members");
    }

    [HumansFact]
    public async Task GetMeters_OwnedRequests_AdminHasNoFallback()
    {
        var teams = Teams(2);
        var team = teams.Values.Single();
        team.Members.Add(new(Guid.NewGuid(), Guid.NewGuid(), "Coordinator", null, TeamMemberRole.Coordinator, Instant.MinValue));
        SetRequests(teams);
        (await _sut.GetMetersAsync(Viewer(RoleNames.Admin))).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_Coordinator_ReceivesMatchingPromptKeys()
    {
        var viewer = Viewer(RoleNames.Board);
        var teams = Teams(2);
        var team = teams.Values.Single();
        team.Members.Add(new(Guid.NewGuid(), viewer, "Coordinator", null, TeamMemberRole.Coordinator, Instant.MinValue));
        SetRequests(teams);
        var meter = (await _sut.GetMetersAsync(viewer)).Should().ContainSingle().Subject;
        meter.Count.Should().Be(2);
        meter.PromptKeys.Should().HaveCount(2).And.OnlyContain(key => key.Source == TeamsNotificationSources.TeamJoinRequestSubmitted.Name);
    }

    [HumansFact]
    public async Task GetMeters_ClosedTeam_ReturnsNothing()
    {
        var team = Teams(2).Values.Single() with { IsActive = false };
        SetRequests(new Dictionary<Guid, TeamInfo> { [team.Id] = team });
        (await _sut.GetMetersAsync(Viewer(RoleNames.Admin))).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_UnrelatedViewer_ReturnsNothing()
    {
        SetRequests(Teams(2));
        (await _sut.GetMetersAsync(Viewer(RoleNames.Board))).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_SuspendedCoordinator_RestoresAdminFallback()
    {
        var teams = Teams(2);
        var member = Guid.NewGuid();
        teams.Values.Single().Members.Add(new(Guid.NewGuid(), member, "Away", null, TeamMemberRole.Coordinator, Instant.MinValue));
        SetRequests(teams);
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [member] = UserFixtures.MakeUserInfo(member) with { State = UserState.Suspended } });
        (await _sut.GetMetersAsync(member)).Should().BeEmpty();
        (await _sut.GetMetersAsync(Viewer(RoleNames.Admin))).Should().ContainSingle().Which.PromptKeys.Should().BeEmpty();
    }

    private void SetRequests(IReadOnlyDictionary<Guid, TeamInfo> teams)
    {
        _teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns(teams);
        foreach (var team in teams.Values)
            _teams.GetPendingRequestsForTeamAsync(team.Id, Arg.Any<CancellationToken>()).Returns(
                Enumerable.Range(0, team.PendingRequestCount).Select(_ => new TeamJoinRequestSnapshot(
                    Guid.NewGuid(), team.Id, team.Name, Guid.NewGuid(), null, Instant.MinValue, team.Slug)).ToList());
    }

    private Guid Viewer(string role)
    {
        var id = Guid.NewGuid();
        _roles.IsUserAdminAsync(id, Arg.Any<CancellationToken>()).Returns(string.Equals(role, RoleNames.Admin, StringComparison.Ordinal));
        return id;
    }

    private static IReadOnlyDictionary<Guid, TeamInfo> Teams(params int[] pending) =>
        pending.Select(count => new TeamInfo(
                Id: Guid.NewGuid(), Name: "T", Description: null, Slug: "t",
                IsActive: true, IsSystemTeam: false, SystemTeamType: SystemTeamType.None,
                RequiresApproval: true, IsPublicPage: false, IsHidden: false,
                IsPromotedToDirectory: false, CreatedAt: Instant.FromUtc(2026, 1, 1, 0, 0),
                Members: [], PendingRequestCount: count))
            .ToDictionary(t => t.Id);
}
