using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Finance.Contracts;
using Humans.Users.Contracts;

namespace Humans.Preapprovals.Services;

/// <summary>
/// Who may do what to a program: Admin and FinanceAdmin administer and manage every program; its managers manage
/// it under any id they have held; the Board views every program and changes nothing.
/// </summary>
internal sealed class PreapprovalsCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    public async Task<bool> CanAdministerAsync(CancellationToken ct = default) =>
        await GetViewerAsync(ct) is { } viewer && await AdministersAsync(viewer.Id, ct);

    public async Task<bool> CanManageAsync(IReadOnlyCollection<Guid> managerUserIds, CancellationToken ct = default) =>
        await GetViewerAsync(ct) is { } viewer && await ManagesAsync(viewer, managerUserIds, ct);

    public async Task<bool> CanViewAsync(IReadOnlyCollection<Guid> managerUserIds, CancellationToken ct = default) =>
        await GetViewerAsync(ct) is { } viewer
        && (await ManagesAsync(viewer, managerUserIds, ct) || await roles.IsUserBoardMemberAsync(viewer.Id, ct));

    public async Task<Guid> RequireAdministratorAsync(CancellationToken ct = default)
    {
        var viewer = await RequireViewerAsync(ct);
        if (!await AdministersAsync(viewer.Id, ct))
            throw new AccessDeniedException("Only an Admin or a Finance Admin does this.");
        return viewer.Id;
    }

    public async Task<Guid> RequireManagerAsync(IReadOnlyCollection<Guid> managerUserIds, CancellationToken ct = default)
    {
        var viewer = await RequireViewerAsync(ct);
        if (!await ManagesAsync(viewer, managerUserIds, ct))
            throw new AccessDeniedException("Only a manager of this program, an Admin or a Finance Admin does this.");
        return viewer.Id;
    }

    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    private async Task<UserInfo?> GetViewerAsync(CancellationToken ct) =>
        caller.UserId is { } id ? await users.GetUserInfoAsync(id, ct) : null;

    private async Task<UserInfo> RequireViewerAsync(CancellationToken ct) =>
        await GetViewerAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");

    private async Task<bool> ManagesAsync(UserInfo viewer, IReadOnlyCollection<Guid> managerUserIds, CancellationToken ct) =>
        viewer.AllUserIds.Any(managerUserIds.Contains) || await AdministersAsync(viewer.Id, ct);

    private async Task<bool> AdministersAsync(Guid userId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct) || await roles.HasActiveRoleAsync(userId, FinanceRoles.FinanceAdmin, ct);
}
