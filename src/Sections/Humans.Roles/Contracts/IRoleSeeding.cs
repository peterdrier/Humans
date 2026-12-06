using Humans.Base.Authorization;

namespace Humans.Roles.Contracts;

/// <summary>
/// The dev/demo fixture seeders' role surface, kept off <see cref="IRoleWrite"/> because no production path calls it.
/// </summary>
public interface IRoleSeeding
{
    /// <summary>
    /// Seed only, no audit entries or membership checks: gives the owner a coordinator role if it has none and seats
    /// each listed person not already in it, adding slots as needed.
    /// </summary>
    Task SeedCoordinatorsAsync(Owner owner, IReadOnlyList<Guid> userIds, CancellationToken ct = default);
}
