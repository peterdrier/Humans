using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Users.Contracts;

namespace Humans.Users.Services;

/// <summary>Who may change a person's account: themselves, or a Users Admin or Admin.</summary>
internal sealed class UsersCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;

    public async Task<Guid> RequireUserIdAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");

    /// <summary>The caller, when they are <paramref name="targetUserId"/> or a Users Admin or Admin.</summary>
    public async Task<Guid> RequireSelfOrUsersAdminAsync(Guid targetUserId, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (userId != targetUserId && !await IsUsersAdminAsync(userId, ct))
            throw new AccessDeniedException("Only the person or a Users Admin does this.");
        return userId;
    }

    /// <summary>Self, Users Admin or Admin; the Board too when <paramref name="viewOnly"/>.</summary>
    public async Task<bool> CanReachEmailsAsync(Guid targetUserId, bool viewOnly, CancellationToken ct = default)
    {
        if (await GetUserIdAsync(ct) is not { } userId)
            return false;
        return userId == targetUserId
            || await IsUsersAdminAsync(userId, ct)
            || (viewOnly && await roles.IsUserBoardMemberAsync(userId, ct));
    }

    public async Task<Guid> RequireUsersAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await IsUsersAdminAsync(userId, ct))
            throw new AccessDeniedException("Only a Users Admin does this.");
        return userId;
    }

    public async Task<Guid> RequireAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin does this.");
        return userId;
    }

    /// <summary>The caller, when they are <paramref name="targetUserId"/> or an Admin.</summary>
    public async Task<Guid> RequireSelfOrAdminAsync(Guid targetUserId, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (userId != targetUserId && !await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only the person or an Admin does this.");
        return userId;
    }

    public async Task<Guid> RequireAdminOrBoardAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct) && !await roles.IsUserBoardMemberAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin or the Board does this.");
        return userId;
    }

    private async Task<bool> IsUsersAdminAsync(Guid userId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct) || await roles.HasActiveRoleAsync(userId, UsersRoles.UsersAdmin, ct);
}
