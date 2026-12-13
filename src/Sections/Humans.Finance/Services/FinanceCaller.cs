using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Finance.Contracts;
using Humans.Users.Contracts;

namespace Humans.Finance.Services;

/// <summary>Who the caller is to Finance: Admin, Finance Admin, or neither.</summary>
internal sealed class FinanceCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    /// <summary>The caller, the survivor for a merged-away cookie, when they hold Finance Admin or Admin.</summary>
    public async Task<Guid> RequireFinanceAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct) && !await roles.HasActiveRoleAsync(userId, FinanceRoles.FinanceAdmin, ct))
            throw new AccessDeniedException("Only Finance Admin or Admin does this.");
        return userId;
    }

    /// <summary>The caller, the survivor for a merged-away cookie, when they hold Admin.</summary>
    public async Task<Guid> RequireAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only Admin does this.");
        return userId;
    }

    private async Task<Guid> RequireUserIdAsync(CancellationToken ct) =>
        (caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null)
        ?? throw new AccessDeniedException("Only a signed-in member does this.");
}
