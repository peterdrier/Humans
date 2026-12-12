using Humans.Base.Authorization;
using Humans.Users.Contracts;

namespace Humans.Notifications.Services;

/// <summary>Whose inbox and meters a read shows: the signed-in caller only.</summary>
internal sealed class NotificationsCaller(ICurrentUserContext caller, IUserService users)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id ?? id : null;
}
