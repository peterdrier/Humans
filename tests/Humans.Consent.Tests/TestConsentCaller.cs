using Humans.Auth.Contracts;
using Humans.Consent.Services;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Consent.Tests;

internal static class TestConsentCaller
{
    /// <summary>A caller who is Admin while <paramref name="isAdmin"/> says so, and holds no other role.</summary>
    public static ConsentCaller Create(FakeCurrentUserContext caller, Func<bool>? isAdmin = null)
    {
        isAdmin ??= () => true;
        var roles = Substitute.For<ISystemRoleService>();
        roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(_ => isAdmin());
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        return new ConsentCaller(caller, users, roles);
    }
}
