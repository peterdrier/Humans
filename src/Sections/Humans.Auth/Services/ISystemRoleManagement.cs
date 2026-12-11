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
    /// False, changing nothing, for an unknown role or one that cannot carry keys
    /// (<c>SystemRoleRules.CarriesPermissionKeys</c>). The caller checks the actor is Admin.
    /// </summary>
    Task<bool> SetRolePermissionsAsync(
        string roleName, IReadOnlyCollection<string> permissionKeys, Guid actorUserId, CancellationToken ct = default);
}

internal sealed record SystemRoleDetailSnapshot(
    Guid UserId,
    string RoleName,
    string UserDisplayName);
