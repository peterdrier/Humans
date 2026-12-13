using Humans.Auth.Contracts;

namespace Humans.Auth.Services;

/// <summary>One person's active roles: the cached unit of <c>CachingSystemRoleService</c>, keyed by user id.</summary>
internal sealed record HeldRoles(IReadOnlyList<SystemRoleSnapshot> Roles)
{
    public static readonly HeldRoles None = new([]);

    private readonly HashSet<string> _names = Roles.Select(role => role.RoleName).ToHashSet(StringComparer.Ordinal);

    public bool Has(string roleName) => _names.Contains(roleName);
}
