using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;

namespace Humans.Shifts.Services;

/// <summary>
/// Who may run a department's shifts: managers edit rotas and shifts, approvers review signups, a volunteer bails
/// their own. The services enforce it; the controllers ask it to show or hide controls.
/// </summary>
internal sealed class ShiftsCaller(
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles,
    IPermissionService permissions)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;

    public async Task<Guid> RequireUserIdAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");

    public async Task<Guid> RequireAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin does this.");
        return userId;
    }

    public Task<bool> CanApproveAsync(Guid departmentTeamId, CancellationToken ct = default) =>
        permissions.HasAsync(ShiftsPermissions.Approve, new Owner(TeamOwner.Kind, departmentTeamId), ct);

    public async Task<Guid> RequireApproverAsync(Guid departmentTeamId, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await CanApproveAsync(departmentTeamId, ct))
            throw new AccessDeniedException("Only one who approves the department's signups does this.");
        return userId;
    }

    public async Task<Guid> RequireManagerAsync(Guid departmentTeamId, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await permissions.HasAsync(ShiftsPermissions.Manage, new Owner(TeamOwner.Kind, departmentTeamId), ct))
            throw new AccessDeniedException("Only one who manages the department's shifts does this.");
        return userId;
    }

    public async Task<bool> CanManageOrApproveAnyAsync(CancellationToken ct = default) =>
        (await permissions.GetOwnersAsync(ShiftsPermissions.Manage, ct)).Count > 0
        || (await permissions.GetOwnersAsync(ShiftsPermissions.Approve, ct)).Count > 0;
}
