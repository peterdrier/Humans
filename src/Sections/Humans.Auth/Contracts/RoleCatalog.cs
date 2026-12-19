using Humans.Base.Interfaces;

namespace Humans.Auth.Contracts;

/// <summary>
/// Every grantable role, composed from the sections' <see cref="ISectionRoles"/> contributions at startup.
/// </summary>
public sealed class RoleCatalog
{
    private readonly Dictionary<string, RoleDefinition> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RoleDefinition> _byTitle = new(StringComparer.OrdinalIgnoreCase);

    public RoleCatalog(IEnumerable<ISectionRoles> contributors)
        : this(contributors.SelectMany(c => c.Roles))
    {
    }

    public RoleCatalog(IEnumerable<RoleDefinition> roles)
    {
        var list = new List<RoleDefinition>();
        foreach (var role in roles)
        {
            if (!_byName.TryAdd(role.Name, role))
                throw new InvalidOperationException($"Role '{role.Name}' is declared by two sections.");
            if (!_byTitle.TryAdd(role.Title, role))
                throw new InvalidOperationException($"Role title '{role.Title}' is used by two roles.");
            list.Add(role);
        }

        Roles = list;
    }

    /// <summary>In contribution order; callers that present roles sort them.</summary>
    public IReadOnlyList<RoleDefinition> Roles { get; }

    public bool Contains(string roleName) => _byName.ContainsKey(roleName);

    public RoleDefinition? Find(string roleName) => _byName.GetValueOrDefault(roleName);

    /// <summary>The role's short label, or the name itself for an unknown role.</summary>
    public string Title(string roleName) => Find(roleName)?.Title ?? roleName;

    /// <summary>Resolves a title as written in prose ("Camps Admin"), ignoring case.</summary>
    public RoleDefinition? FindByTitle(string title) =>
        _byTitle.GetValueOrDefault(title.Trim());
}
