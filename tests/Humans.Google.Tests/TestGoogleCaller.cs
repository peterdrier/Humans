using Humans.Auth.Contracts;
using Humans.Google.Services;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Google.Tests;

internal static class TestGoogleCaller
{
    /// <summary>Every signed-in caller holds Admin unless <paramref name="roles"/> says otherwise.</summary>
    public static GoogleCaller Create(
        FakeCurrentUserContext caller,
        ISystemRoleService? roles = null,
        IPermissionService? permissions = null,
        ITeamService? teams = null,
        bool allowCoordinators = false)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        if (roles is null)
        {
            roles = Substitute.For<ISystemRoleService>();
            roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        }
        return new GoogleCaller(caller, users, roles, permissions ?? Substitute.For<IPermissionService>(),
            teams ?? Substitute.For<ITeamService>(),
            new TeamResourceManagementOptions { AllowCoordinatorsToManageResources = allowCoordinators });
    }
}
