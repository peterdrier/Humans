using Humans.Teams.Contracts;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Shifts.Authorization;
using Humans.Shifts.Contracts;
using Microsoft.AspNetCore.Authorization;
using NSubstitute;
using Xunit;

namespace Humans.Shifts.Tests.Authorization;

public sealed class IsAnyTeamManagerOrCoordinatorHandlerTests
{
    private readonly IShiftService _shiftManagement = Substitute.For<IShiftService>();
    private readonly IsAnyTeamManagerOrCoordinatorHandler _handler;

    public IsAnyTeamManagerOrCoordinatorHandlerTests()
    {
        _handler = new IsAnyTeamManagerOrCoordinatorHandler(_shiftManagement);
        _shiftManagement.CanManageOrApproveAnyShiftsAsync().Returns(false);
    }

    [HumansTheory]
    [InlineData(RoleNames.Admin, true)]
    [InlineData("ShiftsNoInfo", false)]
    [InlineData(ShiftsRoles.ShiftsAdmin, true)]
    [InlineData(RoleNames.Board, true)]
    [InlineData(TeamsRoles.TeamsAdmin, false)]
    public async Task Handle_ManagerRoles_AreAllowed(string role, bool expected)
    {
        var result = await EvaluateAsync(CreateUserWithRole(role));
        result.Should().Be(expected);
    }

    [HumansFact]
    public async Task Handle_UserWithCoordinatedTeams_IsAllowed()
    {
        var userId = Guid.NewGuid();
        _shiftManagement.CanManageOrApproveAnyShiftsAsync().Returns(true);

        var result = await EvaluateAsync(CreateUserInRole(userId, "SomeNonAdminRole"));

        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Handle_NoRoleNoTeams_IsDenied()
    {
        var userId = Guid.NewGuid();
        _shiftManagement.CanManageOrApproveAnyShiftsAsync().Returns(false);

        var result = await EvaluateAsync(CreateUserInRole(userId, "SomeNonAdminRole"));

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task PrivilegedRole_ShortCircuitsWithoutCallingShiftService()
    {
        var result = await EvaluateAsync(CreateUserWithRole(RoleNames.Admin));

        result.Should().BeTrue();
        await _shiftManagement.DidNotReceive().CanManageOrApproveAnyShiftsAsync();
    }

    private async Task<bool> EvaluateAsync(ClaimsPrincipal user)
    {
        var requirement = new IsAnyTeamManagerOrCoordinatorRequirement();
        var context = new AuthorizationHandlerContext([requirement], user, resource: null);
        await _handler.HandleAsync(context);
        return context.HasSucceeded;
    }

    private static ClaimsPrincipal CreateUserWithRole(string role) =>
        CreateUserInRole(Guid.NewGuid(), role);

    private static ClaimsPrincipal CreateUserInRole(Guid userId, string role)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Name, "testuser@example.com"),
            new(ClaimTypes.Role, role),
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }
}
