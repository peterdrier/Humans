using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Surveys.Contracts;

namespace Humans.Surveys.Services;

/// <summary>
/// Who runs a survey and who reads its results. A survey made for a work group belongs to the group: the permission
/// system answers for it. A survey made for no group belongs to its maker. Used by the service, which enforces, and by
/// the authorization handler, which shapes the page.
/// </summary>
internal sealed class SurveyAccess(IPermissionLookup permissions, IEnumerable<IEntityNameContributor> names)
{
    public Task<bool> CanRunAsync(Guid userId, Guid makerId, Guid? madeForId, CancellationToken ct = default)
        => HoldsAsync(userId, SurveysPermissions.Run, makerId, madeForId, ct);

    public Task<bool> CanReadResultsAsync(Guid userId, Guid makerId, Guid? madeForId, CancellationToken ct = default)
        => HoldsAsync(userId, SurveysPermissions.Results, makerId, madeForId, ct);

    /// <summary>The work groups the person may make surveys for.</summary>
    public async Task<IReadOnlySet<Guid>> GetGroupsAsync(Guid userId, string key, CancellationToken ct = default)
        => (await permissions.GetOwnersOfAsync(userId, key, ct))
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

    private Task<bool> HoldsAsync(Guid userId, string key, Guid makerId, Guid? madeForId, CancellationToken ct)
        => madeForId is { } groupId
            ? permissions.HoldsAsync(userId, key, new Owner(SurveysPermissions.WorkgroupKind, groupId), ct)
            : Task.FromResult(makerId != Guid.Empty && makerId == userId);
}
