using Humans.Auth.Contracts;
using Humans.Backdoor.Services;
using Humans.Base.Constants;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Backdoor.Tests;

internal static class TestBackdoorCaller
{
    /// <summary>Roles come from <paramref name="roles"/>; every account resolves to itself.</summary>
    public static BackdoorCaller Create(FakeCurrentUserContext caller, ISystemRoleService roles)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        return new BackdoorCaller(caller, users, roles);
    }

    public static void SignIn(FakeCurrentUserContext caller, ISystemRoleService roles, Guid userId, string[] held)
    {
        caller.AsUser(userId);
        roles.IsUserAdminAsync(userId, Arg.Any<CancellationToken>()).Returns(held.Contains(RoleNames.Admin));
        roles.IsUserBoardMemberAsync(userId, Arg.Any<CancellationToken>()).Returns(held.Contains(RoleNames.Board));
    }
}
