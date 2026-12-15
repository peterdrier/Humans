using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Shifts.Services;
using Humans.Users.Contracts;
using NSubstitute;

namespace Humans.Shifts.Tests;

internal static class TestShiftsCaller
{
    /// <summary>
    /// A signed-in caller holds every permission and Admin while <paramref name="holdsAll"/> says so, else what
    /// <paramref name="lookup"/> says their id holds, so one stub serves both the caller's checks and the volunteer's
    /// own approval right.
    /// </summary>
    public static ShiftsCaller Create(
        FakeCurrentUserContext caller, IPermissionLookup? lookup = null, Func<bool>? holdsAll = null)
    {
        holdsAll ??= () => false;
        var roles = Substitute.For<ISystemRoleService>();
        roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(_ => holdsAll());
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        return new ShiftsCaller(caller, users, roles,
            new LookupPermissions(caller, lookup ?? Substitute.For<IPermissionLookup>(), holdsAll),
            Substitute.For<IBurnSettingsService>(), Substitute.For<IShiftRowView>());
    }

    public static ShiftsCaller CreateReader(
        Guid userId, IUserService users, IBurnSettingsService settings, IShiftRowView views,
        IPermissionService? permissions = null, ISystemRoleService? roles = null)
    {
        var caller = new FakeCurrentUserContext();
        caller.AsUser(userId);
        return new(caller, users, roles ?? Substitute.For<ISystemRoleService>(),
            permissions ?? Substitute.For<IPermissionService>(), settings, views);
    }

    private sealed class LookupPermissions(ICurrentUserContext caller, IPermissionLookup lookup, Func<bool> holdsAll)
        : IPermissionService
    {
        public async Task<bool> HasAsync(string key, Owner owner, CancellationToken ct = default) =>
            caller.UserId is { } id && (holdsAll() || await lookup.HoldsAsync(id, key, owner, ct));

        public Task<bool> HasAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(caller.UserId is not null && holdsAll());

        public async Task<IReadOnlyList<Owner>> GetOwnersAsync(string key, CancellationToken ct = default) =>
            caller.UserId is { } id ? await lookup.GetOwnersOfAsync(id, key, ct) ?? [] : [];

        public async Task RequireAsync(string key, Owner owner, CancellationToken ct = default)
        {
            if (!await HasAsync(key, owner, ct))
                throw new AccessDeniedException(key);
        }
    }
}
