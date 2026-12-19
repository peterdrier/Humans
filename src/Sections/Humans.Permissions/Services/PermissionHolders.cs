using Humans.Base.Authorization;
using Humans.Permissions.Contracts;

namespace Humans.Permissions.Services;

/// <summary>
/// Who holds which permission, keyed by owner, so a check is one lookup. A holding reaches its own owner and every
/// active owner below it, under <see cref="PermissionService.HoldingGrants"/>; a system-wide holding (no owner) is
/// kept apart, by key, under <see cref="PermissionService.GrantsEverywhere"/>. Both count a holding of a higher verb
/// (<see cref="PermissionLadder"/>). Admin roles are not folded in, since Auth answers those per person. Built from
/// every owner kind and source, and built again when any of them reports a new <c>Version</c>.
/// </summary>
internal sealed class PermissionHolders(
    IEnumerable<ISectionPermissions> sections,
    IEnumerable<IOwnerKind> ownerKinds,
    IEnumerable<IPermissionSource> sources)
{
    private readonly Lazy<Dictionary<string, Permission>> _catalog = new(() => BuildCatalog(sections));
    private PermissionLadder? _ladder;
    private readonly SemaphoreSlim _buildLock = new(1, 1);
    private Index? _index;

    /// <summary>The people holding each permission key on one owner.</summary>
    internal sealed record OwnerEntry(IReadOnlyDictionary<string, HashSet<Guid>> Holders)
    {
        public bool Holds(Guid userId, string key) => Holders.TryGetValue(key, out var users) && users.Contains(userId);
    }

    private sealed record Index(
        long[] Versions,
        IReadOnlyDictionary<Owner, OwnerEntry> Owners,
        IReadOnlyDictionary<string, HashSet<Guid>> Everywhere);

    public Permission Find(string key) =>
        _catalog.Value.TryGetValue(key, out var permission)
            ? permission
            : throw new ArgumentException($"No section declares the permission '{key}'.", nameof(key));

    /// <summary>The permissions whose holding answers for this one, under <see cref="PermissionLadder"/>.</summary>
    public IReadOnlyList<Permission> Satisfying(Permission permission) =>
        (_ladder ??= new PermissionLadder(_catalog.Value.Values)).Satisfying(permission);

    /// <summary>Every owner of every registered kind, inactive ones included.</summary>
    public async Task<IReadOnlyDictionary<Owner, OwnerEntry>> GetOwnersAsync(CancellationToken ct) =>
        (await GetIndexAsync(ct)).Owners;

    /// <summary>The people holding each declared key through a system-wide holding.</summary>
    public async Task<IReadOnlyDictionary<string, HashSet<Guid>>> GetEverywhereAsync(CancellationToken ct) =>
        (await GetIndexAsync(ct)).Everywhere;

    private async Task<Index> GetIndexAsync(CancellationToken ct)
    {
        var versions = Versions();
        if (_index is { } current && current.Versions.SequenceEqual(versions))
            return current;

        await _buildLock.WaitAsync(ct);
        try
        {
            versions = Versions();
            if (_index is { } built && built.Versions.SequenceEqual(versions))
                return built;

            var holdings = new List<Holding>();
            foreach (var source in sources)
                holdings.AddRange(await source.GetHoldingsAsync(ct));

            _index = new Index(versions, await BuildOwnersAsync(holdings, ct), BuildEverywhere(holdings));
            return _index;
        }
        finally
        {
            _buildLock.Release();
        }
    }

    private long[] Versions() =>
        [.. ownerKinds.Select(kind => kind.Version), .. sources.Select(source => source.Version)];

    private Dictionary<string, HashSet<Guid>> BuildEverywhere(IReadOnlyList<Holding> holdings)
    {
        var everywhere = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        foreach (var permission in _catalog.Value.Values)
        {
            var users = holdings.Where(h => PermissionService.GrantsEverywhere(h, Satisfying(permission))).Select(h => h.UserId).ToHashSet();
            if (users.Count > 0)
                everywhere[permission.Key] = users;
        }

        return everywhere;
    }

    private async Task<Dictionary<Owner, OwnerEntry>> BuildOwnersAsync(IReadOnlyList<Holding> holdings, CancellationToken ct)
    {
        var owners = new Dictionary<Owner, OwnerEntry>();
        foreach (var kind in ownerKinds)
        {
            var tree = (await kind.GetOwnersAsync(ct)).ToDictionary(node => node.Id);
            var children = tree.Values
                .Where(node => node.ParentId is not null)
                .ToLookup(node => node.ParentId!.Value, node => node.Id);
            var permissions = _catalog.Value.Values
                .Where(p => p.OwnerKinds.Contains(kind.Kind, StringComparer.Ordinal))
                .ToList();

            var holders = tree.Keys.ToDictionary(id => id, _ => new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal));
            foreach (var holding in holdings)
            {
                if (holding.Owner is not { } owner
                    || !string.Equals(owner.Kind, kind.Kind, StringComparison.Ordinal)
                    || !tree.TryGetValue(owner.Id, out var node))
                    continue;

                foreach (var permission in permissions.Where(p => PermissionService.HoldingGrants(holding, owner.Kind, node, Satisfying(p))))
                {
                    foreach (var reached in Subtree(node.Id, children).Where(id => tree[id].IsActive))
                    {
                        if (!holders[reached].TryGetValue(permission.Key, out var users))
                            holders[reached][permission.Key] = users = [];
                        users.Add(holding.UserId);
                    }
                }
            }

            foreach (var node in tree.Values)
                owners[new Owner(kind.Kind, node.Id)] = new OwnerEntry(holders[node.Id]);
        }

        return owners;
    }

    private static IEnumerable<Guid> Subtree(Guid id, ILookup<Guid, Guid> children)
    {
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>([id]);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current))
                continue;
            yield return current;
            foreach (var child in children[current])
                pending.Push(child);
        }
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
