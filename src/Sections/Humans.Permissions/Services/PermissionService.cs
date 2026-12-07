using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Permissions.Services;

/// <summary>
/// The rules live here, so sources stay simple: a coordinator holds every permission that applies to the owner's
/// kind; a holding reaches the owner and everything below it; a top-level-only permission counts only holdings on a
/// top-level owner; holdings on inactive or system owners, and on inactive targets, count for nothing; Admin and the
/// permission's admin roles hold it on every owner.
/// </summary>
internal sealed class PermissionService(
    IEnumerable<ISectionPermissions> sections,
    IEnumerable<IOwnerKind> ownerKinds,
    IEnumerable<IPermissionSource> sources,
    ISystemRoleService roleAssignments,
    IEnumerable<IEntityNameContributor> entityNames,
    IStringLocalizerFactory localizers) : IPermissionService, IPermissionOverviewService
{
    private readonly Lazy<Dictionary<string, Permission>> _byKey = new(() => BuildCatalog(sections));

    public IReadOnlyList<Permission> Permissions =>
        [.. _byKey.Value.Values.OrderBy(p => p.Key, StringComparer.Ordinal)];

    public async Task<bool> HasAsync(Guid userId, string key, Owner owner, CancellationToken ct = default)
    {
        var permission = Find(key);
        if (!permission.OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal))
            return false;

        var tree = await GetTreeAsync(owner.Kind, ct);
        if (!tree.TryGetValue(owner.Id, out var target))
            return false;

        if (await HoldsAdminRoleAsync(userId, permission, ct))
            return true;

        if (!target.IsActive)
            return false;

        var granting = await GetGrantingOwnerIdsAsync(userId, permission, owner.Kind, tree, ct);
        return SelfOrAncestorIn(target, tree, granting);
    }

    public async Task<IReadOnlyList<Owner>> GetOwnersAsync(Guid userId, string key, CancellationToken ct = default)
    {
        var permission = Find(key);
        var isAdmin = await HoldsAdminRoleAsync(userId, permission, ct);
        var owners = new List<Owner>();

        foreach (var kind in permission.OwnerKinds)
        {
            var tree = await GetTreeAsync(kind, ct);
            if (isAdmin)
            {
                owners.AddRange(tree.Keys.Select(id => new Owner(kind, id)));
                continue;
            }

            var granting = await GetGrantingOwnerIdsAsync(userId, permission, kind, tree, ct);
            if (granting.Count == 0)
                continue;

            owners.AddRange(tree.Values
                .Where(node => node.IsActive && SelfOrAncestorIn(node, tree, granting))
                .Select(node => new Owner(kind, node.Id)));
        }

        return owners;
    }

    public async Task<PermissionOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        var allPermissions = Permissions;
        var trees = await LoadTreesAsync(ct);
        var allHoldings = await LoadHoldingsAsync(ct);
        var names = await ResolveOwnerNamesAsync(trees, ct);
        var roleUsers = await LoadGlobalRoleHoldersAsync(allPermissions, ct);

        var grants = BuildGlobalGrants(allPermissions, roleUsers);
        grants.AddRange(BuildScopedGrants(allPermissions, trees, allHoldings, names));

        var catalog = allPermissions.Select(p => BuildCatalogEntry(p, roleUsers, grants)).ToList();
        var owners = trees
            .SelectMany(kv => kv.Value.Values
                .Where(n => n.IsActive && !n.IsSystem)
                .Select(n => new OwnerSummary(n.Id, kv.Key, FormatOwnerName(n, kv.Value, names))))
            .ToList();

        return new PermissionOverview(catalog, grants, owners);
    }

    private Permission Find(string key) =>
        _byKey.Value.TryGetValue(key, out var permission)
            ? permission
            : throw new ArgumentException($"No section declares the permission '{key}'.", nameof(key));

    private async Task<bool> HoldsAdminRoleAsync(Guid userId, Permission permission, CancellationToken ct)
    {
        var held = await roleAssignments.GetActiveForUserAsync(userId, ct);
        return held.Any(r =>
            string.Equals(r.RoleName, RoleNames.Admin, StringComparison.Ordinal)
            || permission.AdminRoles.Contains(r.RoleName, StringComparer.Ordinal));
    }

    private async Task<Dictionary<Guid, OwnerNode>> GetTreeAsync(string kind, CancellationToken ct)
    {
        var ownerKind = ownerKinds.FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.Ordinal));
        if (ownerKind is null)
            return [];

        var nodes = await ownerKind.GetOwnersAsync(ct);
        return nodes.ToDictionary(n => n.Id);
    }

    private async Task<HashSet<Guid>> GetGrantingOwnerIdsAsync(
        Guid userId, Permission permission, string kind, Dictionary<Guid, OwnerNode> tree, CancellationToken ct)
    {
        var granting = new HashSet<Guid>();
        foreach (var source in sources)
        {
            foreach (var holding in await source.GetHoldingsAsync(ct))
            {
                if (holding.UserId != userId
                    || !string.Equals(holding.Owner.Kind, kind, StringComparison.Ordinal)
                    || !tree.TryGetValue(holding.Owner.Id, out var node)
                    || !node.IsActive
                    || node.IsSystem
                    || (permission.TopLevelOnly && node.ParentId is not null))
                    continue;

                if (holding.IsCoordinator || holding.Keys.Contains(permission.Key, StringComparer.Ordinal))
                    granting.Add(node.Id);
            }
        }

        return granting;
    }

    private async Task<Dictionary<string, Dictionary<Guid, OwnerNode>>> LoadTreesAsync(CancellationToken ct)
    {
        var trees = new Dictionary<string, Dictionary<Guid, OwnerNode>>(StringComparer.Ordinal);
        foreach (var ownerKind in ownerKinds)
        {
            var nodes = await ownerKind.GetOwnersAsync(ct);
            trees[ownerKind.Kind] = nodes.ToDictionary(n => n.Id);
        }

        return trees;
    }

    private async Task<List<Holding>> LoadHoldingsAsync(CancellationToken ct)
    {
        var holdings = new List<Holding>();
        foreach (var source in sources)
            holdings.AddRange(await source.GetHoldingsAsync(ct));

        return holdings;
    }

    private async Task<Dictionary<Guid, string>> ResolveOwnerNamesAsync(
        Dictionary<string, Dictionary<Guid, OwnerNode>> trees, CancellationToken ct)
    {
        var ids = trees.Values.SelectMany(t => t.Keys).Distinct().ToList();
        var names = new Dictionary<Guid, string>();
        if (ids.Count == 0)
            return names;

        foreach (var contributor in entityNames)
        {
            foreach (var (id, entity) in await contributor.ResolveNamesAsync(ids, ct))
                names.TryAdd(id, entity.DisplayName);
        }

        return names;
    }

    private async Task<Dictionary<string, IReadOnlyList<Guid>>> LoadGlobalRoleHoldersAsync(
        IReadOnlyList<Permission> allPermissions, CancellationToken ct)
    {
        var roleNames = allPermissions
            .SelectMany(p => p.AdminRoles)
            .Prepend(RoleNames.Admin)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var roleUsers = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
        foreach (var roleName in roleNames)
            roleUsers[roleName] = await roleAssignments.GetActiveUserIdsInRoleAsync(roleName, ct);

        return roleUsers;
    }

    private static List<PermissionGrant> BuildGlobalGrants(
        IReadOnlyList<Permission> allPermissions,
        Dictionary<string, IReadOnlyList<Guid>> roleUsers)
    {
        var grants = new List<PermissionGrant>();
        var allKeys = allPermissions.Select(p => p.Key).ToList();

        foreach (var (roleName, userIds) in roleUsers)
        {
            var keys = string.Equals(roleName, RoleNames.Admin, StringComparison.Ordinal)
                ? allKeys
                : allPermissions
                    .Where(p => p.AdminRoles.Contains(roleName, StringComparer.Ordinal))
                    .Select(p => p.Key)
                    .ToList();
            if (keys.Count == 0)
                continue;

            var source = $"System role: {roleName}";
            foreach (var userId in userIds.Distinct())
            {
                grants.Add(new PermissionGrant(
                    userId, IsGlobal: true, Owner: null, OwnerName: null,
                    InheritedOwners: [], IsCoordinator: false, keys, source));
            }
        }

        return grants;
    }

    private static List<PermissionGrant> BuildScopedGrants(
        IReadOnlyList<Permission> allPermissions,
        Dictionary<string, Dictionary<Guid, OwnerNode>> trees,
        IReadOnlyList<Holding> holdings,
        Dictionary<Guid, string> names)
    {
        var grants = new List<PermissionGrant>();
        var descendantsByOwner = new Dictionary<Owner, IReadOnlyList<OwnerSummary>>();

        foreach (var holding in holdings)
        {
            if (!trees.TryGetValue(holding.Owner.Kind, out var tree)
                || !tree.TryGetValue(holding.Owner.Id, out var node)
                || !node.IsActive
                || node.IsSystem)
                continue;

            var effectiveKeys = allPermissions
                .Where(p => p.OwnerKinds.Contains(holding.Owner.Kind, StringComparer.Ordinal)
                    && (!p.TopLevelOnly || node.ParentId is null)
                    && (holding.IsCoordinator || holding.Keys.Contains(p.Key, StringComparer.Ordinal)))
                .Select(p => p.Key)
                .ToList();
            if (effectiveKeys.Count == 0)
                continue;

            if (!descendantsByOwner.TryGetValue(holding.Owner, out var inherited))
            {
                inherited = ActiveDescendants(holding.Owner.Kind, node.Id, tree, names);
                descendantsByOwner[holding.Owner] = inherited;
            }

            grants.Add(new PermissionGrant(
                holding.UserId,
                IsGlobal: false,
                holding.Owner,
                FormatOwnerName(node, tree, names),
                inherited,
                holding.IsCoordinator,
                effectiveKeys,
                holding.Source));
        }

        return grants;
    }

    private PermissionCatalogEntry BuildCatalogEntry(
        Permission permission,
        Dictionary<string, IReadOnlyList<Guid>> roleUsers,
        IReadOnlyList<PermissionGrant> grants)
    {
        var adminRoles = permission.AdminRoles
            .Prepend(RoleNames.Admin)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var globalHolders = adminRoles
            .Where(roleUsers.ContainsKey)
            .SelectMany(r => roleUsers[r])
            .Distinct()
            .Count();

        var scopedMatching = grants
            .Where(g => !g.IsGlobal && g.PermissionKeys.Contains(permission.Key, StringComparer.Ordinal))
            .ToList();

        var localizer = localizers.Create(permission.Resource);
        return new PermissionCatalogEntry(
            permission.Key,
            localizer[permission.Title].Value,
            localizer[permission.Blurb].Value,
            permission.OwnerKinds,
            permission.TopLevelOnly,
            adminRoles,
            globalHolders,
            scopedMatching.Select(g => g.UserId).Distinct().Count(),
            scopedMatching.Count);
    }

    private static IReadOnlyList<OwnerSummary> ActiveDescendants(
        string kind, Guid rootId, Dictionary<Guid, OwnerNode> tree, Dictionary<Guid, string> names)
    {
        var rootSet = new HashSet<Guid> { rootId };
        return tree.Values
            .Where(n => n.IsActive && n.Id != rootId && SelfOrAncestorIn(n, tree, rootSet))
            .Select(n => new OwnerSummary(n.Id, kind, FormatOwnerName(n, tree, names)))
            .ToList();
    }

    private static string FormatOwnerName(
        OwnerNode node, Dictionary<Guid, OwnerNode> tree, Dictionary<Guid, string> names)
    {
        var name = names.GetValueOrDefault(node.Id, node.Id.ToString());
        if (node.ParentId is { } parentId && tree.TryGetValue(parentId, out var parent) && parent.IsActive)
            return $"{names.GetValueOrDefault(parent.Id, parent.Id.ToString())} › {name}";
        return name;
    }

    private static bool SelfOrAncestorIn(OwnerNode node, Dictionary<Guid, OwnerNode> tree, HashSet<Guid> granting)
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

    private static Dictionary<string, Permission> BuildCatalog(IEnumerable<ISectionPermissions> sections)
    {
        var byKey = new Dictionary<string, Permission>(StringComparer.Ordinal);
        foreach (var permission in sections.SelectMany(s => s.Permissions))
        {
            if (!byKey.TryAdd(permission.Key, permission))
                throw new InvalidOperationException($"Permission '{permission.Key}' is declared by two sections.");
        }

        return byKey;
    }
}
