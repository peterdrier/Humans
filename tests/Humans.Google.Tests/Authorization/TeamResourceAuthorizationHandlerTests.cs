using System.Security.Claims;
using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Enums;
using Humans.Google.Authorization;
using Humans.Google.Contracts;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Google.Tests.Authorization;

/// <summary>
/// The team-resources gate: TeamsAdmin/Admin manage any team; everyone else, Board included, needs the
/// resource-manager permission on the team's department, and only while coordinators may manage resources.
/// </summary>
public sealed class TeamResourceAuthorizationHandlerTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private FakeCurrentUserContext Caller { get; } = new();

    public TeamResourceAuthorizationHandlerTests() => Caller.AsUser(_userId);

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TeamsAdminOrAdmin_Succeeds_WithoutPermissionCheck(bool admin)
    {
        if (admin) _roles.IsUserAdminAsync(_userId, Arg.Any<CancellationToken>()).Returns(true);
        else _roles.IsUserTeamsAdminAsync(_userId, Arg.Any<CancellationToken>()).Returns(true);

        (await EvaluateAsync(Team(Guid.NewGuid(), parentTeamId: null))).Should().BeTrue();
        _permissions.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubTeam_IsCheckedAtItsDepartment(bool departmentManager)
    {
        var departmentId = Guid.NewGuid();
        Holds(departmentId, departmentManager);

        (await EvaluateAsync(Team(Guid.NewGuid(), parentTeamId: departmentId))).Should().Be(departmentManager);
    }

    [HumansFact]
    public async Task CoordinatorsOff_PermissionHolder_IsDenied()
    {
        var team = Team(Guid.NewGuid(), parentTeamId: null);
        Holds(team.Id, true);

        (await EvaluateAsync(team, allowCoordinators: false)).Should().BeFalse();
    }

    [HumansFact]
    public async Task NobodyCaller_IsDenied()
    {
        Caller.AsNobody();
        _roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        (await EvaluateAsync(Team(Guid.NewGuid(), parentTeamId: null))).Should().BeFalse();
    }

    private void Holds(Guid departmentId, bool holds) =>
        _permissions.HasAsync(GooglePermissions.ManageResources, new Owner(TeamOwner.Kind, departmentId),
            Arg.Any<CancellationToken>()).Returns(holds);

    private async Task<bool> EvaluateAsync(TeamInfo team, bool allowCoordinators = true)
    {
        var caller = TestGoogleCaller.Create(Caller, _roles, _permissions, allowCoordinators: allowCoordinators);
        var handler = new TeamResourceAuthorizationHandler(caller);
        var user = new ClaimsPrincipal(new ClaimsIdentity([], "test"));
        var context = new AuthorizationHandlerContext([TeamResourceManageRequirement.Instance], user, team);
        await handler.HandleAsync(context);
        return context.HasSucceeded;
    }

    private static TeamInfo Team(Guid id, Guid? parentTeamId) =>
        new(id, "Team", null, "team", true, false, SystemTeamType.None,
            false, false, false, false, Instant.MinValue, [], ParentTeamId: parentTeamId);
}
