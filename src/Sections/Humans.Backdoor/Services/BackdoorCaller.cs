using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Users.Contracts;

namespace Humans.Backdoor.Services;

/// <summary>
/// Who sees and manages keys and connections: the owner manages their own; Board and Admin see all; Admin manages
/// all.
/// </summary>
internal sealed class BackdoorCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;

    /// <summary>The caller when they own <paramref name="ownerUserId"/>'s row or are an Admin; null otherwise.</summary>
    public async Task<Guid?> GetManagerOfAsync(Guid ownerUserId, CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && (userId == ownerUserId || await roles.IsUserAdminAsync(userId, ct))
            ? userId
            : null;

    /// <summary>The caller, whether they see every row, and whether they manage every row.</summary>
    public async Task<(Guid? UserId, bool SeesAll, bool ManagesAll)> GetViewerAsync(CancellationToken ct = default)
    {
        if (await GetUserIdAsync(ct) is not { } userId)
            return (null, false, false);
        var isAdmin = await roles.IsUserAdminAsync(userId, ct);
        return (userId, isAdmin || await roles.IsUserBoardMemberAsync(userId, ct), isAdmin);
    }
}
