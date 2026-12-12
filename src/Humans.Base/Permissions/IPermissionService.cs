using Humans.Base.Authorization;
using Humans.Base.Interfaces;

namespace Humans.Permissions.Contracts;

/// <summary>
/// May the caller do this, on this owner or system-wide? The caller comes from <see cref="ICurrentUserContext"/>:
/// nobody signed in holds nothing, and a system caller holds everything. Worked out on every call from the system roles
/// the person holds and what the permission sources say; nothing is stored.
/// </summary>
public interface IPermissionService : IOrchestrator
{
    Task<bool> HasAsync(string key, Owner owner, CancellationToken ct = default);

    /// <summary>For a system-wide permission (no owner kinds); throws for one that applies to owners.</summary>
    Task<bool> HasAsync(string key, CancellationToken ct = default);

    /// <summary>Every owner the caller holds the permission on. <c>.Count &gt; 0</c> answers "can do this somewhere".</summary>
    Task<IReadOnlyList<Owner>> GetOwnersAsync(string key, CancellationToken ct = default);

    /// <summary>Throws <see cref="AccessDeniedException"/> when the caller does not hold the permission.</summary>
    Task RequireAsync(string key, Owner owner, CancellationToken ct = default);
}
