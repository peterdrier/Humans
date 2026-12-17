using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Permissions.Authorization;
using Humans.Permissions.Contracts;
using Microsoft.AspNetCore.Authorization;
using NSubstitute;
using Xunit;

namespace Humans.Permissions.Tests;

public sealed class PermissionHandlerTests
{
    private static readonly Permission TeamsManage = new(
        "Teams.Manage", "Manage the team", "", ["Team"], TopLevelOnly: false, AdminRoles: [], typeof(PermissionHandlerTests));

    private readonly IPermissionLookup _permissions = Substitute.For<IPermissionLookup>();
    private readonly IPermissionService _callerPermissions = Substitute.For<IPermissionService>();

    [HumansTheory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Handle_OwnerResource_ChecksSignedInId(bool held, bool expected)
    {
        var userId = Guid.NewGuid();
        var owner = new Owner("Team", Guid.NewGuid());
        _permissions.HoldsAsync(userId, TeamsManage.Key, owner, Arg.Any<CancellationToken>()).Returns(held);
        var requirement = new PermissionRequirement(TeamsManage);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));
        var context = new AuthorizationHandlerContext([requirement], principal, owner);

        await new PermissionHandler(_permissions, _callerPermissions).HandleAsync(context);

        context.HasSucceeded.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Handle_NoOwnerResource_ChecksCaller(bool held, bool expected)
    {
        var roster = new Permission(
            "EarlyEntry.Roster", "See the roster", "", [], TopLevelOnly: false, AdminRoles: [], typeof(PermissionHandlerTests));
        _callerPermissions.HasAsync(roster.Key, Arg.Any<CancellationToken>()).Returns(held);
        var requirement = new PermissionRequirement(roster);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        var context = new AuthorizationHandlerContext([requirement], principal, resource: new object());

        await new PermissionHandler(_permissions, _callerPermissions).HandleAsync(context);

        context.HasSucceeded.Should().Be(expected);
    }
}
