using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;

namespace Humans.Campaigns.Services;

/// <summary>Admin runs campaigns; a Tickets Admin may also generate their discount codes.</summary>
internal sealed class CampaignsCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    public async Task<Guid> RequireAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin does this.");
        return userId;
    }

    public async Task<Guid> RequireTicketsAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct) && !await roles.HasActiveRoleAsync(userId, TicketsRoles.TicketsAdmin, ct))
            throw new AccessDeniedException("Only an Admin or a Tickets Admin does this.");
        return userId;
    }

    /// <summary>The caller's account, the survivor for a merged-away cookie.</summary>
    private async Task<Guid> RequireUserIdAsync(CancellationToken ct) =>
        caller.UserId is { } id && (await users.GetUserInfoAsync(id, ct))?.Id is { } userId
            ? userId
            : throw new AccessDeniedException("Only a signed-in member does this.");
}
