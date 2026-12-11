using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Consent.Contracts;
using Humans.Users.Contracts;

namespace Humans.Consent.Services;

/// <summary>Who may change legal documents (Board, Admin) and review consent checks (Consent Admin, Board, Admin).</summary>
internal sealed class ConsentCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    private async Task<Guid> RequireUserIdAsync(CancellationToken ct) =>
        caller.UserId is { } id && (await users.GetUserInfoAsync(id, ct))?.Id is { } userId
            ? userId
            : throw new AccessDeniedException("Only a signed-in member does this.");

    public async Task<Guid> RequireBoardOrAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await IsBoardOrAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin or the Board does this.");
        return userId;
    }

    public async Task<Guid> RequireReviewerAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await IsBoardOrAdminAsync(userId, ct) && !await roles.HasActiveRoleAsync(userId, ConsentRoles.ConsentAdmin, ct))
            throw new AccessDeniedException("Only a Consent Admin, an Admin or the Board does this.");
        return userId;
    }

    private async Task<bool> IsBoardOrAdminAsync(Guid userId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct) || await roles.IsUserBoardMemberAsync(userId, ct);
}
