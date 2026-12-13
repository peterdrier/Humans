using Humans.Auth.Contracts;
using Humans.Camps.Contracts;
using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Services;
using Humans.Users.Contracts;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Store.Tests;

internal static class TestStoreCaller
{
    /// <summary>Every signed-in caller holds Admin unless <paramref name="roles"/> says otherwise.</summary>
    public static StoreCaller Create(
        FakeCurrentUserContext caller,
        ISystemRoleService? roles = null,
        ICampService? camps = null,
        IPermissionService? permissions = null,
        ISettingsService? settings = null,
        IClock? clock = null)
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        if (roles is null)
        {
            roles = Substitute.For<ISystemRoleService>();
            roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        }
        return new StoreCaller(caller, users, roles, camps ?? Substitute.For<ICampService>(),
            permissions ?? Substitute.For<IPermissionService>(), settings ?? Substitute.For<ISettingsService>(),
            clock ?? new FakeClock(Instant.FromUtc(2026, 3, 14, 12, 0)));
    }
}
