using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Events.Contracts;
using Humans.Users.Contracts;

namespace Humans.Events.Services;

/// <summary>Who the caller is to Events: an Events Admin (or Admin), or anyone else.</summary>
internal sealed class EventsCaller(ICurrentUserContext caller, ISystemRoleService systemRoles, IUserService users)
{
    /// <summary>The caller, when they hold Events Admin or Admin.</summary>
    public async Task<Guid> RequireManagerAsync(CancellationToken ct)
    {
        var userId = caller.RequireUserId();
        // A merged-away account acts as its survivor, whose id the role rows carry.
        var survivorId = (await users.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        if (!await systemRoles.IsUserAdminAsync(survivorId, ct)
            && !await systemRoles.HasActiveRoleAsync(survivorId, EventsRoles.EventsAdmin, ct))
            throw new AccessDeniedException("Only Events Admin or Admin does this.");
        return userId;
    }
}
