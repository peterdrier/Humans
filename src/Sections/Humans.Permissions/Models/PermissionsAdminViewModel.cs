using Humans.Permissions.Services;

namespace Humans.Permissions.Models;

internal sealed record PermissionsAdminViewModel(
    IReadOnlyList<PermissionCatalogEntry> Catalog,
    IReadOnlyList<PermissionGrant> Grants,
    IReadOnlyList<OwnerSummary> Owners,
    int GlobalHolderCount,
    int ScopedGrantCount,
    int OwnersWithHoldingsCount,
    string? SelectedPermission,
    Guid? SelectedOwnerId,
    Guid? SelectedUserId,
    IReadOnlyList<string> SelectedUserPermissions)
{
    public bool HasFilter =>
        !string.IsNullOrWhiteSpace(SelectedPermission)
        || SelectedOwnerId.HasValue
        || SelectedUserId.HasValue;
}
