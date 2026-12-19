using Humans.Auth.Contracts;

namespace Humans.Auth.Services;

/// <summary>Every face resolves to the same <c>CachingSystemRoleService</c> singleton.</summary>
internal interface ISystemRoleManagement : ISystemRoleService, ISystemRoleWrite
{
    Task<SystemRoleDetailSnapshot?> GetByIdAsync(Guid assignmentId, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, int>> GetActiveCountsByRoleAsync(CancellationToken ct = default);

    /// <summary>Every permission key every system role carries.</summary>
    Task<IReadOnlyList<SystemRolePermissionRow>> GetRolePermissionsAsync(CancellationToken ct = default);

    /// <summary>
    /// Makes <paramref name="permissionKeys"/> exactly the keys the role carries, auditing each key added or removed.
    /// Only an Admin or a system caller may: anyone else gets <c>AccessDeniedException</c>. False, changing nothing,
    /// for an unknown role, one that cannot carry keys (<c>SystemRoleRules.CarriesPermissionKeys</c>), or a key to
    /// add that no section declares. A key the role already carries is kept or removed whether declared or not.
    /// </summary>
    Task<bool> SetRolePermissionsAsync(
        string roleName, IReadOnlyCollection<string> permissionKeys, CancellationToken ct = default);
}

internal sealed record SystemRoleDetailSnapshot(
    Guid UserId,
    string RoleName,
    string UserDisplayName);
