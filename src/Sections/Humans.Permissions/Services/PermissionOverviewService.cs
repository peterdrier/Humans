using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Permissions.Services;

/// <summary>
/// Builds <c>/Permissions/Admin</c>'s who-holds-what view from the same owner trees, holdings (system-wide ones
/// included) and admin roles the engine reads, plus owner display names.
/// </summary>
internal sealed class PermissionOverviewService(
    IEnumerable<ISectionPermissions> sections,
    IEnumerable<IOwnerKind> ownerKinds,
    IEnumerable<IPermissionSource> sources,
    ISystemRoleService roleAssignments,
    IEnumerable<IEntityNameContributor> entityNames,
    IStringLocalizerFactory localizers) : IPermissionOverviewService
{
    public async Task<PermissionOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        IReadOnlyList<Permission> allPermissions =
            [.. sections.SelectMany(s => s.Permissions).OrderBy(p => p.Key, StringComparer.Ordinal)];
        var ladder = new PermissionLadder(allPermissions);
        var trees = await LoadTreesAsync(ct);
        var allHoldings = await LoadHoldingsAsync(ct);
        var names = await ResolveOwnerNamesAsync(trees, ct);
        var roleUsers = await LoadGlobalRoleHoldersAsync(allPermissions, ct);

        var grants = BuildGlobalGrants(allPermissions, ladder, roleUsers);
        grants.AddRange(BuildSystemWideGrants(allPermissions, ladder, allHoldings));
        grants.AddRange(BuildScopedGrants(allPermissions, ladder, trees, allHoldings, names));

        var catalog = allPermissions.Select(p => BuildCatalogEntry(p, ladder, grants)).ToList();
        var owners = trees
            .SelectMany(kv => kv.Value.Values
                .Where(n => n.IsActive && !n.IsSystem)
                .Select(n => new OwnerSummary(n.Id, FormatOwnerName(n, kv.Value, names))))
            .ToList();

        return new PermissionOverview(catalog, grants, owners);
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
        PermissionLadder ladder,
        Dictionary<string, IReadOnlyList<Guid>> roleUsers)
    {
        var grants = new List<PermissionGrant>();
        var allKeys = allPermissions.Select(p => p.Key).ToList();

        foreach (var (roleName, userIds) in roleUsers)
        {
            var keys = string.Equals(roleName, RoleNames.Admin, StringComparison.Ordinal)
                ? allKeys
                : [.. allPermissions
                    .Where(p => PermissionService.IsAdminRole(roleName, ladder.Satisfying(p)))
                    .Select(p => p.Key)];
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

    private static List<PermissionGrant> BuildSystemWideGrants(
        IReadOnlyList<Permission> allPermissions, PermissionLadder ladder, IReadOnlyList<Holding> holdings)
    {
        var grants = new List<PermissionGrant>();
        foreach (var holding in holdings.Where(h => h.Owner is null))
        {
            var keys = allPermissions
                .Where(p => PermissionService.GrantsEverywhere(holding, ladder.Satisfying(p)))
                .Select(p => p.Key)
                .ToList();
            if (keys.Count == 0)
                continue;

            grants.Add(new PermissionGrant(
                holding.UserId, IsGlobal: true, Owner: null, OwnerName: null,
                InheritedOwners: [], IsCoordinator: false, keys, holding.Source));
        }

        return grants;
    }

    private static List<PermissionGrant> BuildScopedGrants(
        IReadOnlyList<Permission> allPermissions,
        PermissionLadder ladder,
        Dictionary<string, Dictionary<Guid, OwnerNode>> trees,
        IReadOnlyList<Holding> holdings,
        Dictionary<Guid, string> names)
    {
        var grants = new List<PermissionGrant>();
        var descendantsByOwner = new Dictionary<Owner, IReadOnlyList<OwnerSummary>>();

        foreach (var holding in holdings)
        {
            if (holding.Owner is not { } owner
                || !trees.TryGetValue(owner.Kind, out var tree)
                || !tree.TryGetValue(owner.Id, out var node))
                continue;

            var effectiveKeys = allPermissions
                .Where(p => p.OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal)
                    && PermissionService.HoldingGrants(holding, owner.Kind, node, ladder.Satisfying(p)))
                .Select(p => p.Key)
                .ToList();
            if (effectiveKeys.Count == 0)
                continue;

            if (!descendantsByOwner.TryGetValue(owner, out var inherited))
            {
                inherited = ActiveDescendants(node.Id, tree, names);
                descendantsByOwner[owner] = inherited;
            }

            grants.Add(new PermissionGrant(
                holding.UserId,
                IsGlobal: false,
                owner,
                FormatOwnerName(node, tree, names),
                inherited,
                holding.IsCoordinator,
                effectiveKeys,
                holding.Source));
        }

        return grants;
    }

    private PermissionCatalogEntry BuildCatalogEntry(
        Permission permission, PermissionLadder ladder, IReadOnlyList<PermissionGrant> grants)
    {
        var adminRoles = ladder.Satisfying(permission)
            .SelectMany(p => p.AdminRoles)
            .Prepend(RoleNames.Admin)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var matching = grants
            .Where(g => g.PermissionKeys.Contains(permission.Key, StringComparer.Ordinal))
            .ToList();

        var localizer = localizers.Create(permission.Resource);
        return new PermissionCatalogEntry(
            permission.Key,
            localizer[permission.Title].Value,
            localizer[permission.Blurb].Value,
            permission.OwnerKinds,
            permission.TopLevelOnly,
            adminRoles,
            matching.Where(g => g.IsGlobal).Select(g => g.UserId).Distinct().Count(),
            matching.Where(g => !g.IsGlobal).Select(g => g.UserId).Distinct().Count());
    }

    private static IReadOnlyList<OwnerSummary> ActiveDescendants(
        Guid rootId, Dictionary<Guid, OwnerNode> tree, Dictionary<Guid, string> names)
    {
        var rootSet = new HashSet<Guid> { rootId };
        return [.. tree.Values
            .Where(n => n.IsActive && n.Id != rootId && PermissionService.SelfOrAncestorIn(n, tree, rootSet))
            .Select(n => new OwnerSummary(n.Id, FormatOwnerName(n, tree, names)))];
    }

    private static string FormatOwnerName(
        OwnerNode node, Dictionary<Guid, OwnerNode> tree, Dictionary<Guid, string> names)
    {
        var name = names.GetValueOrDefault(node.Id, node.Id.ToString());
        if (node.ParentId is { } parentId && tree.TryGetValue(parentId, out var parent) && parent.IsActive)
            return $"{names.GetValueOrDefault(parent.Id, parent.Id.ToString())} › {name}";
        return name;
    }
}
