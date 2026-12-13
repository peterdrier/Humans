using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Google.Contracts;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;

namespace Humans.Google.Services;

/// <summary>
/// Who may change Google settings: Admin for the Workspace and sync tools; the person or a Users Admin for their
/// Workspace identity; TeamsAdmin, Admin, or (when enabled) the department's resource managers for team resources.
/// </summary>
internal sealed class GoogleCaller(
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles,
    IPermissionService permissions,
    ITeamService teams,
    TeamResourceManagementOptions resourceOptions)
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

    /// <summary>The caller, when they are <paramref name="targetUserId"/> or a Users Admin or Admin.</summary>
    public async Task<Guid> RequireSelfOrUsersAdminAsync(Guid targetUserId, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (userId != targetUserId
            && !await roles.IsUserAdminAsync(userId, ct)
            && !await roles.HasActiveRoleAsync(userId, UsersRoles.UsersAdmin, ct))
            throw new AccessDeniedException("Only the person or a Users Admin does this.");
        return userId;
    }

    /// <summary>
    /// Rights over a team's resources sit on its department, so a sub-team's coordinators do not pass.
    /// </summary>
    public async Task<bool> CanManageTeamResourcesAsync(TeamInfo team, CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await ManagesAsync(userId, team.ParentTeamId ?? team.Id, ct);

    /// <summary>The caller, when they manage <paramref name="teamId"/>'s resources.</summary>
    public async Task<Guid> RequireTeamResourcesManagerAsync(Guid teamId, CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        var team = await teams.GetTeamAsync(teamId, ct);
        if (!await ManagesAsync(userId, team?.ParentTeamId ?? teamId, ct))
            throw new AccessDeniedException("The caller may not manage this team's resources.");
        return userId;
    }

    private async Task<bool> ManagesAsync(Guid userId, Guid departmentId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct)
        || await roles.IsUserTeamsAdminAsync(userId, ct)
        || (resourceOptions.AllowCoordinatorsToManageResources
            && await permissions.HasAsync(
                GooglePermissions.ManageResources, new Owner(TeamOwner.Kind, departmentId), ct));
}
