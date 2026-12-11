using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Permissions.Contracts;
using Humans.Users.Contracts;

namespace Humans.Permissions.Services;

/// <summary>
/// The rules live here, so sources stay simple: a coordinator holds every permission that applies to the owner's
/// kind; a holding reaches the owner and everything below it; a top-level-only permission counts only holdings on a
/// top-level owner; holdings on inactive or system owners, and on inactive targets, count for nothing; Admin, the
/// permission's admin roles and a system-wide holding of its key (a system role carrying it) hold it on every owner,
/// and are the only ways to hold a system-wide permission.
/// </summary>
internal sealed class PermissionService(
    PermissionHolders holders,
    ISystemRoleService roleAssignments,
    ICurrentUserContext caller,
    IUserService users) : IPermissionService, IPermissionLookup
{
    public async Task<bool> HasAsync(string key, Owner owner, CancellationToken ct = default)
    {
        if (caller.SystemName is not null)
            return holders.Find(key).OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal);

        return await PersonAsync(ct) is { } userId && await HoldsAsync(userId, key, owner, ct);
    }

    public async Task<bool> HasAsync(string key, CancellationToken ct = default)
    {
        var permission = FindSystemWide(key);
        if (caller.SystemName is not null)
            return true;

        return await PersonAsync(ct) is { } userId && await HoldsEverywhereAsync(userId, permission, ct);
    }

    public async Task<IReadOnlyList<Owner>> GetOwnersAsync(string key, CancellationToken ct = default)
    {
        if (caller.SystemName is not null)
            return await GetEveryOwnerAsync(holders.Find(key), ct);

        return await PersonAsync(ct) is { } userId ? await GetOwnersOfAsync(userId, key, ct) : [];
    }

    /// <summary>
    /// The caller's surviving account: a cookie can still carry a merged-away id, and holdings and system roles live
    /// on the survivor. A missing account holds nothing.
    /// </summary>
    private async Task<Guid?> PersonAsync(CancellationToken ct) =>
        caller.UserId is { } cookieId ? (await users.GetUserInfoAsync(cookieId, ct))?.Id : null;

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

    public async Task<bool> HoldsAsync(Guid userId, string key, CancellationToken ct = default) =>
        await HoldsEverywhereAsync(userId, FindSystemWide(key), ct);

    public async Task<IReadOnlyList<Owner>> GetOwnersOfAsync(Guid userId, string key, CancellationToken ct = default)
    {
        var permission = holders.Find(key);
        if (await HoldsEverywhereAsync(userId, permission, ct))
            return await GetEveryOwnerAsync(permission, ct);

        return (await holders.GetOwnersAsync(ct))
            .Where(pair => pair.Value.Holds(userId, key))
            .Select(pair => pair.Key)
            .ToList();
    }

    private async Task<IReadOnlyList<Owner>> GetEveryOwnerAsync(Permission permission, CancellationToken ct) =>
        (await holders.GetOwnersAsync(ct)).Keys
            .Where(owner => permission.OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal))
            .ToList();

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
        return held.Any(r =>
            string.Equals(r.RoleName, RoleNames.Admin, StringComparison.Ordinal)
            || permission.AdminRoles.Contains(r.RoleName, StringComparer.Ordinal));
    }

    /// <summary>The one rule for what a holding grants on its own owner; the admin overview applies it too.</summary>
    internal static bool HoldingGrants(Holding holding, OwnerNode node, Permission permission) =>
        node.IsActive
        && !node.IsSystem
        && (!permission.TopLevelOnly || node.ParentId is null)
        && (holding.IsCoordinator || holding.Keys.Contains(permission.Key, StringComparer.Ordinal));

    /// <summary>A system-wide holding grants its keys everywhere; the admin overview applies it too.</summary>
    internal static bool GrantsEverywhere(Holding holding, Permission permission) =>
        holding.Owner is null && holding.Keys.Contains(permission.Key, StringComparer.Ordinal);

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
