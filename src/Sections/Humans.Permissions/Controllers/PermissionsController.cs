using Humans.Base.Controllers;
using Humans.Permissions.Contracts;
using Humans.Permissions.Models;
using Humans.Permissions.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Permissions.Controllers;

[Authorize(Policy = PermissionsPolicies.Read)]
[Route("Permissions")]
internal sealed class PermissionsController(
    IPermissionOverviewService overviewService,
    IUserService userService) : HumansControllerBase(userService)
{
    [HttpGet("Admin")]
    public async Task<IActionResult> Admin(string? permission, Guid? ownerId, Guid? userId)
    {
        var overview = await overviewService.GetOverviewAsync();
        var selectedPermission = string.IsNullOrWhiteSpace(permission) ? null : permission.Trim();

        var filteredGrants = overview.Grants
            .Where(g => Matches(g, selectedPermission, ownerId, userId))
            .OrderByDescending(g => g.IsGlobal)
            .ThenBy(g => g.OwnerName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Source, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.UserId)
            .ToList();

        var selectedUserPermissions = userId.HasValue
            ? filteredGrants
                .SelectMany(g => g.PermissionKeys)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList()
            : [];

        var viewModel = new PermissionsAdminViewModel(
            Catalog: overview.Catalog.OrderBy(c => c.Key, StringComparer.Ordinal).ToList(),
            Grants: filteredGrants,
            Owners: overview.Owners.OrderBy(o => o.OwnerName, StringComparer.OrdinalIgnoreCase).ToList(),
            GlobalHolderCount: overview.Grants.Where(g => g.IsGlobal).Select(g => g.UserId).Distinct().Count(),
            ScopedGrantCount: overview.Grants.Count(g => !g.IsGlobal),
            OwnersWithHoldingsCount: overview.Grants
                .Where(g => g.Owner is not null)
                .Select(g => g.Owner)
                .Distinct()
                .Count(),
            SelectedPermission: selectedPermission,
            SelectedOwnerId: ownerId,
            SelectedUserId: userId,
            SelectedUserPermissions: selectedUserPermissions);

        return View(viewModel);
    }

    private static bool Matches(PermissionGrant grant, string? permission, Guid? ownerId, Guid? userId)
    {
        if (permission is not null && !grant.PermissionKeys.Contains(permission, StringComparer.Ordinal))
            return false;

        if (ownerId.HasValue
            && !grant.IsGlobal
            && grant.Owner?.Id != ownerId.Value
            && !grant.InheritedOwners.Any(d => d.Id == ownerId.Value))
            return false;

        if (userId.HasValue && grant.UserId != userId.Value)
            return false;

        return true;
    }
}
