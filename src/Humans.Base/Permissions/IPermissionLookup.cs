using Humans.Base.Attributes;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;

namespace Humans.Permissions.Contracts;

/// <summary>
/// What another person holds: a read, not an authorization decision. Only the types on the HUM0054 allow-list take
/// it; anything else checks the caller through <see cref="IPermissionService"/>.
/// </summary>
[InternalContract]
public interface IPermissionLookup : IOrchestrator
{
    Task<bool> HoldsAsync(Guid userId, string key, Owner owner, CancellationToken ct = default);

    /// <summary>For a system-wide permission (no owner kinds); throws for one that applies to owners.</summary>
    Task<bool> HoldsAsync(Guid userId, string key, CancellationToken ct = default);

    Task<IReadOnlyList<Owner>> GetOwnersOfAsync(Guid userId, string key, CancellationToken ct = default);
}
