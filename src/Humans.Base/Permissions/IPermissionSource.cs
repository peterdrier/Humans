using Humans.Base.Attributes;
using Humans.Base.Authorization;

namespace Humans.Permissions.Contracts;

/// <summary>
/// A section that knows what people hold on owners, such as Roles, or system-wide, such as Auth's system roles.
/// Implement it on the section's caching singleton, under the same DI rule as <see cref="IOwnerKind"/>.
/// </summary>
[InternalContract]
public interface IPermissionSource
{
    /// <summary>Moves whenever the holdings served may have changed: the caching singleton's <c>Generation</c>.</summary>
    long Version { get; }

    /// <summary>Every active holding from this source, served from the section's cache.</summary>
    Task<IReadOnlyList<Holding>> GetHoldingsAsync(CancellationToken ct = default);
}

/// <summary>What one person holds on one owner, or system-wide.</summary>
/// <param name="UserId">Who holds it.</param>
/// <param name="Owner">Where the holding is; null for a system-wide holding, whose keys count on every owner and
/// for system-wide permissions.</param>
/// <param name="IsCoordinator">The owner's coordinator role: every permission that applies to the owner's kind.
/// Ignored on a system-wide holding.</param>
/// <param name="Keys">Permission keys held when not the coordinator. Keys no section declares are ignored.</param>
/// <param name="Source">Short human-readable reason for the holding (e.g. "Role: Shift planner", "System role: Admin").</param>
public sealed record Holding(Guid UserId, Owner? Owner, bool IsCoordinator, IReadOnlyList<string> Keys, string Source);
