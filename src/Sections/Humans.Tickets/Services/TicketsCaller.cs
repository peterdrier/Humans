using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;

namespace Humans.Tickets.Services;

/// <summary>Who the caller is to Tickets: Admin, Tickets Admin, or a signed-in person.</summary>
internal sealed class TicketsCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;

    /// <summary>The caller, when they hold Tickets Admin or Admin.</summary>
    public async Task<Guid> RequireTicketsAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct) && !await roles.HasActiveRoleAsync(userId, TicketsRoles.TicketsAdmin, ct))
            throw new AccessDeniedException("Only Tickets Admin or Admin does this.");
        return userId;
    }

    /// <summary>The caller, when they hold Admin.</summary>
    public async Task<Guid> RequireAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only Admin does this.");
        return userId;
    }

    private async Task<Guid> RequireUserIdAsync(CancellationToken ct) =>
        await GetUserIdAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");
}
