using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Roles.Contracts;

/// <summary>The Roles writes other sections call.</summary>
public interface IRoleWrite : IApplicationService
{
    /// <summary>
    /// Takes the person out of every role on the owner, audited as <paramref name="actorUserId"/>. Owner sections call
    /// it before ending a membership. Does nothing when they hold none.
    /// </summary>
    Task RemoveAsync(Owner owner, Guid userId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Brings one of an owner section's old roles into Roles, for Teams' <c>teams.move-roles</c>; goes when that
    /// migration retires. A role with the same id is already here: nothing to do. A role of the same name on the owner
    /// (ignoring case) gets only the holders it lacks, in its free slots. Otherwise the role is created with its id,
    /// slots and holders' assigned times. The role and its holders save at once and are audited, as
    /// <paramref name="actorUserId"/> or, when null, as a system run. Holders must already be members of the owner.
    /// </summary>
    /// <returns>Why not, or null once the role and its holders are in Roles.</returns>
    Task<string?> ImportAsync(Owner owner, RoleImport role, Guid? actorUserId, CancellationToken ct = default);
}

/// <summary>An old role as <see cref="IRoleWrite.ImportAsync"/> takes it. Priorities shorter than the slot count are padded.</summary>
public sealed record RoleImport(
    Guid Id,
    string Name,
    string? Description,
    int SlotCount,
    IReadOnlyList<SlotPriority> Priorities,
    int SortOrder,
    RolePeriod Period,
    int? EstimatedHours,
    bool IsPublic,
    bool IsCoordinator,
    IReadOnlyList<RoleImportHolder> Holders);

/// <summary>A holder to seat, distinct per role.</summary>
/// <param name="UserId">The holder, already resolved past any merge.</param>
/// <param name="Slot">Zero-based; kept when the role is created, otherwise the lowest free slot is used.</param>
/// <param name="AssignedAt">Kept, for the holder's data export.</param>
public sealed record RoleImportHolder(Guid UserId, int Slot, Instant AssignedAt);
