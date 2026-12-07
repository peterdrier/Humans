using Humans.Base.Authorization;
using Humans.Base.Interfaces;

namespace Humans.Permissions.Services;

/// <summary>
/// Section-internal read for <c>/Permissions/Admin</c>. Stays off <see cref="Contracts.IPermissionService"/> so no
/// other section couples to the admin overview shape.
/// </summary>
internal interface IPermissionOverviewService : IOrchestrator
{
    Task<PermissionOverview> GetOverviewAsync(CancellationToken ct = default);
}

internal sealed record PermissionOverview(
    IReadOnlyList<PermissionCatalogEntry> Catalog,
    IReadOnlyList<PermissionGrant> Grants,
    IReadOnlyList<OwnerSummary> Owners);

internal sealed record PermissionCatalogEntry(
    string Key,
    string Title,
    string Blurb,
    IReadOnlyList<string> OwnerKinds,
    bool TopLevelOnly,
    IReadOnlyList<string> AdminRoles,
    int GlobalHolderCount,
    int ScopedHolderCount,
    int ScopedGrantCount);

internal sealed record PermissionGrant(
    Guid UserId,
    bool IsGlobal,
    Owner? Owner,
    string? OwnerName,
    IReadOnlyList<OwnerSummary> InheritedOwners,
    bool IsCoordinator,
    IReadOnlyList<string> PermissionKeys,
    string Source);

internal sealed record OwnerSummary(Guid Id, string Kind, string OwnerName);
