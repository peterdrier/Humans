using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;

namespace Humans.Gate.Services;

/// <summary>Who the caller is to the Gate: the gate-terminal account, a Tickets Admin, or an Admin.</summary>
internal sealed class GateCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    /// <summary>The caller, when they may admit at the gate: the gate terminal, Tickets Admin or Admin. Never Board.</summary>
    public async Task<Guid> RequireAdmitterAsync(CancellationToken ct)
    {
        // The gate terminal holds no roles; it is admitted by its well-known id.
        if (caller.UserId == SystemUserIds.GateTerminal)
            return SystemUserIds.GateTerminal;
        return await RequireTicketsAdminAsync(ct);
    }

    /// <summary>The caller, when they hold Tickets Admin or Admin.</summary>
    public async Task<Guid> RequireTicketsAdminAsync(CancellationToken ct)
    {
        var id = caller.RequireUserId();
        // A merged-away account acts as its survivor, whose id the role rows carry.
        var userId = (await users.GetUserInfoAsync(id, ct))?.Id ?? id;
        if (!await roles.IsUserAdminAsync(userId, ct) && !await roles.HasActiveRoleAsync(userId, TicketsRoles.TicketsAdmin, ct))
            throw new AccessDeniedException("Only Tickets Admin or Admin does this.");
        return userId;
    }
}
