using NodaTime;
using Humans.Base.Constants;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Shifts.Contracts;
using Humans.Shifts.Services.Dtos;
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
    IPermissionService permissions,
    IBurnSettingsService settings,
    IShiftRowView views)
{
    internal static IReadOnlyList<string> ReadRoles { get; } = [RoleNames.Admin, RoleNames.Board, ShiftsRoles.ShiftsAdmin];

    public async Task<(bool CanManage, bool CanApprove, bool CanRead)> GetPlanningAccessAsync(
        Guid teamId, CancellationToken ct = default)
    {
        if (caller.UserId is not { } userId) return (false, false, false);
        var canManage = await permissions.HasAsync(ShiftsPermissions.Manage, TeamOwner.Of(teamId), ct);
        var canApprove = await CanApproveAsync(teamId, ct);
        if (canManage || canApprove) return (canManage, canApprove, true);
        var assignments = await roles.GetActiveForUserAsync(userId, ct);
        return (false, false, assignments.Any(role => ReadRoles.Contains(role.RoleName, StringComparer.Ordinal)));
    }

    public async Task<IReadOnlySet<Guid>> GetBailLocksAsync(
        IReadOnlyList<ShiftUserSignup> signups, BurnSettingsInfo? calendar, Instant now, CancellationToken ct = default)
    {
        var locked = new HashSet<Guid>();
        if (calendar is null) return locked;
        foreach (var team in signups.Where(signup => signup.Shift.IsEarlyEntry).GroupBy(signup => signup.Rota.TeamId))
        {
            if (await IsEarlyEntryBailLockedAsync(team.Key, calendar, now, ct))
                locked.UnionWith(team.Select(signup => signup.Id));
        }
        return locked;
    }

    public async Task<bool> IsEarlyEntryBailLockedAsync(
        Guid teamId, BurnSettingsInfo calendar, Instant now, CancellationToken ct = default) =>
        calendar.IsEarlyEntryClosed(now) && !await CanApproveAsync(teamId, ct);

    public async Task<ShiftBrowseAccess> GetBrowseAccessAsync(CancellationToken ct = default)
    {
        var user = caller.UserId is { } id ? await users.GetUserInfoAsync(id, ct) : null;
        if (user is null) return new(ShiftBrowseStatus.SignInRequired);
        if (!user.HasRequiredNameFields) return new(ShiftBrowseStatus.NameRequired, user);
        var calendar = await settings.GetActiveAsync(ct);
        if (calendar is null) return new(ShiftBrowseStatus.NoActiveEvent, user);
        var privileged = await CanManageOrApproveAnyAsync(ct);
        var view = await views.GetUserAsync(user.Id, ct);
        var status = calendar.IsShiftBrowsingOpen || privileged || view.Signups.Count > 0
            ? ShiftBrowseStatus.Allowed : ShiftBrowseStatus.Closed;
        var flags = privileged
            ? ShiftBrowseQueryFlags.IncludeAdminOnly | ShiftBrowseQueryFlags.IncludeHidden
            : ShiftBrowseQueryFlags.None;
        return new(status, user, calendar, view, flags);
    }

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

    public async Task<Guid> RequireShiftAdminAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await roles.IsUserAdminAsync(userId, ct)
            && !await roles.HasActiveRoleAsync(userId, ShiftsRoles.ShiftsAdmin, ct))
            throw new AccessDeniedException("Only a Shifts Admin does this.");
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

internal enum ShiftBrowseStatus { SignInRequired, NameRequired, NoActiveEvent, Closed, Allowed }

internal sealed record ShiftBrowseAccess(
    ShiftBrowseStatus Status,
    UserInfo? User = null,
    BurnSettingsInfo? Calendar = null,
    ShiftUserView? UserView = null,
    ShiftBrowseQueryFlags Flags = ShiftBrowseQueryFlags.None)
{
    public bool IsPrivileged => Flags.HasFlag(ShiftBrowseQueryFlags.IncludeHidden);
}
