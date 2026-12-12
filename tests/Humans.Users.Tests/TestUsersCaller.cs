using Humans.Auth.Contracts;
using Humans.Users.Contracts;
using Humans.Users.Services;
using NSubstitute;

namespace Humans.Users.Tests;

internal static class TestUsersCaller
{
    /// <summary>Every signed-in caller holds Admin unless <paramref name="roles"/> says otherwise.</summary>
    public static UsersCaller Create(FakeCurrentUserContext caller, ISystemRoleService? roles = null)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        if (roles is null)
        {
            roles = Substitute.For<ISystemRoleService>();
            roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        }
        return new UsersCaller(caller, users, roles);
    }
}
