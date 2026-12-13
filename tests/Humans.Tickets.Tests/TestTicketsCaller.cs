using Humans.Auth.Contracts;
using Humans.Tickets.Services;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Tickets.Tests;

internal static class TestTicketsCaller
{
    /// <summary>Every signed-in caller holds Admin unless <paramref name="roles"/> says otherwise.</summary>
    public static TicketsCaller Create(FakeCurrentUserContext caller, ISystemRoleService? roles = null)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        if (roles is null)
        {
            roles = Substitute.For<ISystemRoleService>();
            roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        }
        return new TicketsCaller(caller, users, roles);
    }
}
