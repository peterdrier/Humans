using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Surveys.Authorization;
using Humans.Surveys.Contracts;
using Humans.Users.Contracts;

namespace Humans.Surveys.Services;

/// <summary>
/// What the caller may do with a survey. A survey made for a work group belongs to the group: the permission system
/// answers for it, its coordinators running the survey (<see cref="SurveysPermissions.Manage"/>) and its members
/// seeing it (<see cref="SurveysPermissions.View"/>). A survey made for no group belongs to its maker, who does both.
/// Surveys Admin and Admin manage every survey;
/// Board also sees every one. Used by the services, which enforce, and by the authorization handler, which shapes
/// the page.
/// </summary>
internal sealed class SurveysCaller(
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles,
    IPermissionService permissions,
    IEnumerable<IEntityNameContributor> names)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for the system or nobody.</summary>
    public async Task<Guid?> GetUserIdAsync(CancellationToken ct = default) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;

    public async Task<Guid> RequireUserIdAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");

    /// <summary>Surveys Admin or Admin.</summary>
    public async Task<bool> ManagesEverySurveyAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await ManagesAsync(userId, ct);

    /// <summary>Surveys Admin, Board or Admin.</summary>
    public async Task<bool> SeesEverySurveyAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await SeesAsync(userId, ct);

    public async Task<Guid> RequireManagerAsync(CancellationToken ct = default)
    {
        var userId = await RequireUserIdAsync(ct);
        if (!await ManagesAsync(userId, ct))
            throw new AccessDeniedException("Only a Surveys Admin or an Admin does this.");
        return userId;
    }

    /// <summary>The one rule for every survey operation; <paramref name="status"/> is the effective status.</summary>
    public async Task<bool> CanAsync(
        SurveyOperation operation, SurveyStatus status, Guid makerId, Guid? madeForId, bool sharesResults,
        CancellationToken ct = default)
    {
        if (await GetUserIdAsync(ct) is not { } userId) return false;
        var closed = status == SurveyStatus.Closed;

        return operation switch
        {
            SurveyOperation.Edit => await ManagesAsync(userId, ct)
                || (status == SurveyStatus.Draft && await RunsAsync()),
            SurveyOperation.Submit => status == SurveyStatus.Draft && await RunsAsync(),
            SurveyOperation.ViewResults => await SeesAsync(userId, ct) || (closed && await ViewsAsync()),
            SurveyOperation.ExportResults => await ManagesAsync(userId, ct) || (closed && await RunsAsync()),
            SurveyOperation.ViewSharedResults => closed && sharesResults,
            SurveyOperation.Preview => await SeesAsync(userId, ct) || await ViewsAsync(),
            _ => false,
        };

        Task<bool> RunsAsync() => HoldsAsync(userId, SurveysPermissions.Manage, makerId, madeForId, ct);
        Task<bool> ViewsAsync() => HoldsAsync(userId, SurveysPermissions.View, makerId, madeForId, ct);
    }

    /// <summary>Whether the caller runs a survey made by <paramref name="makerId"/> for <paramref name="madeForId"/>.</summary>
    public async Task<bool> RunsAsync(Guid makerId, Guid? madeForId, CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await HoldsAsync(userId, SurveysPermissions.Manage, makerId, madeForId, ct);

    /// <summary>The work groups the caller holds <paramref name="key"/> on.</summary>
    public async Task<IReadOnlySet<Guid>> GetGroupsAsync(string key, CancellationToken ct = default)
        => (await permissions.GetOwnersAsync(key, ct))
            .Where(owner => string.Equals(owner.Kind, SurveysPermissions.WorkgroupKind, StringComparison.Ordinal))
            .Select(owner => owner.Id)
            .ToHashSet();

    /// <summary>Work group names by id; an id no section names is left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(
        IReadOnlyCollection<Guid> groupIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, string>();
        if (groupIds.Count == 0) return result;
        foreach (var contributor in names)
        {
            foreach (var (id, name) in await contributor.ResolveNamesAsync(groupIds, ct))
                result.TryAdd(id, name.DisplayName);
        }
        return result;
    }

    private async Task<bool> ManagesAsync(Guid userId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct) || await roles.HasActiveRoleAsync(userId, SurveysRoles.SurveysAdmin, ct);

    private async Task<bool> SeesAsync(Guid userId, CancellationToken ct) =>
        await ManagesAsync(userId, ct) || await roles.IsUserBoardMemberAsync(userId, ct);

    private Task<bool> HoldsAsync(Guid userId, string key, Guid makerId, Guid? madeForId, CancellationToken ct)
        => madeForId is { } groupId
            ? permissions.HasAsync(key, new Owner(SurveysPermissions.WorkgroupKind, groupId), ct)
            : Task.FromResult(makerId != Guid.Empty && makerId == userId);
}
