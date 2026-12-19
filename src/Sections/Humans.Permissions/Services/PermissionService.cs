using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Permissions.Contracts;

namespace Humans.Permissions.Services;

/// <summary>
/// The rules live here, so sources stay simple: a coordinator holds every permission that applies to the owner's
/// kind; a holding reaches the owner and everything below it; a top-level-only permission counts only holdings on a
/// top-level owner; holdings on inactive or system owners, and on inactive targets, count for nothing; Admin, the
/// permission's admin roles and a system-wide holding of its key (a system role carrying it) hold it on every owner,
/// and are the only ways to hold a system-wide permission. Everywhere a key counts, the higher verb on its noun counts
/// for it too (<see cref="PermissionLadder"/>).
/// </summary>
internal sealed class PermissionService(
    PermissionHolders holders,
    ISystemRoleService roleAssignments,
    ICurrentUserContext caller) : IPermissionService, IPermissionLookup
{
    public async Task<bool> HasAsync(string key, Owner owner, CancellationToken ct = default)
    {
        if (caller.SystemName is not null)
            return holders.Find(key).OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal);

        return caller.UserId is { } userId && await HoldsAsync(userId, key, owner, ct);
    }

    public async Task<bool> HasAsync(string key, CancellationToken ct = default)
    {
        var permission = FindSystemWide(key);
        if (caller.SystemName is not null)
            return true;

        return caller.UserId is { } userId && await HoldsEverywhereAsync(userId, permission, ct);
    }

    public async Task<IReadOnlyList<Owner>> GetOwnersAsync(string key, CancellationToken ct = default)
    {
        if (caller.SystemName is not null)
            return await GetEveryOwnerAsync(holders.Find(key), ct);

        return caller.UserId is { } userId ? await GetOwnersOfAsync(userId, key, ct) : [];
    }

    public async Task RequireAsync(string key, Owner owner, CancellationToken ct = default)
    {
        if (!await HasAsync(key, owner, ct))
            throw new AccessDeniedException($"The caller does not hold '{key}' on {owner.Kind} {owner.Id}.");
    }

    public async Task<bool> HoldsAsync(Guid userId, string key, Owner owner, CancellationToken ct = default)
    {
        var permission = holders.Find(key);
        if (!permission.OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal)
            || !(await holders.GetOwnersAsync(ct)).TryGetValue(owner, out var entry))
            return false;

        return await HoldsEverywhereAsync(userId, permission, ct) || entry.Holds(userId, key);
    }

    public async Task<IReadOnlyList<Owner>> GetOwnersOfAsync(Guid userId, string key, CancellationToken ct = default)
    {
        var permission = holders.Find(key);
        if (await HoldsEverywhereAsync(userId, permission, ct))
            return await GetEveryOwnerAsync(permission, ct);

        return [.. (await holders.GetOwnersAsync(ct))
            .Where(pair => pair.Value.Holds(userId, key))
            .Select(pair => pair.Key)];
    }

    private async Task<IReadOnlyList<Owner>> GetEveryOwnerAsync(Permission permission, CancellationToken ct) =>
        [.. (await holders.GetOwnersAsync(ct)).Keys.Where(owner => permission.OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal))];

    private Permission FindSystemWide(string key)
    {
        var permission = holders.Find(key);
        return permission.OwnerKinds.Count == 0
            ? permission
            : throw new ArgumentException($"The permission '{key}' applies to owners: check it on one.", nameof(key));
    }

    private async Task<bool> HoldsEverywhereAsync(Guid userId, Permission permission, CancellationToken ct) =>
        await HoldsAdminRoleAsync(userId, permission, ct)
        || ((await holders.GetEverywhereAsync(ct)).TryGetValue(permission.Key, out var users) && users.Contains(userId));

    private async Task<bool> HoldsAdminRoleAsync(Guid userId, Permission permission, CancellationToken ct)
    {
        var held = await roleAssignments.GetActiveForUserAsync(userId, ct);
        var satisfying = holders.Satisfying(permission);
        return held.Any(r =>
            string.Equals(r.RoleName, RoleNames.Admin, StringComparison.Ordinal) || IsAdminRole(r.RoleName, satisfying));
    }

    /// <summary>
    /// The one rule for what a holding grants on its own owner; the admin overview applies it too.
    /// <paramref name="satisfying"/> is the permission asked about and the higher verbs on its noun: holding any of
    /// them here, under that one's own kinds and top-level rule, grants it.
    /// </summary>
    internal static bool HoldingGrants(Holding holding, string kind, OwnerNode node, IReadOnlyList<Permission> satisfying) =>
        node.IsActive
        && !node.IsSystem
        && satisfying.Any(permission =>
            permission.OwnerKinds.Contains(kind, StringComparer.Ordinal)
            && (!permission.TopLevelOnly || node.ParentId is null)
            && (holding.IsCoordinator || holding.Keys.Contains(permission.Key, StringComparer.Ordinal)));

    /// <summary>A system-wide holding grants its keys, and the verbs below them, everywhere; the admin overview applies it too.</summary>
    internal static bool GrantsEverywhere(Holding holding, IReadOnlyList<Permission> satisfying) =>
        holding.Owner is null && satisfying.Any(permission => holding.Keys.Contains(permission.Key, StringComparer.Ordinal));

    /// <summary>The system role holds the permission in code, directly or through a higher verb.</summary>
    internal static bool IsAdminRole(string roleName, IReadOnlyList<Permission> satisfying) =>
        satisfying.Any(permission => permission.AdminRoles.Contains(roleName, StringComparer.Ordinal));

    internal static bool SelfOrAncestorIn(OwnerNode node, Dictionary<Guid, OwnerNode> tree, HashSet<Guid> granting)
    {
        var visited = new HashSet<Guid>();
        for (OwnerNode? current = node; current is not null && visited.Add(current.Id);
             current = current.ParentId is { } parentId ? tree.GetValueOrDefault(parentId) : null)
        {
            if (granting.Contains(current.Id))
                return true;
        }

        return false;
    }
}
