using Humans.Auth.Authorization;
using Humans.Auth.Contracts;
using Humans.Auth.Models;
using Humans.Auth.Services;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Permissions.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Auth.Controllers;

/// <summary>
/// Which permission keys each system role carries. Admin only, by role and never by a permission: whoever could edit
/// role keys could grant themselves anything. Admin-only page: English per memory/code/localization-admin-exempt.md.
/// </summary>
[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("Auth/Admin/Roles/Permissions")]
internal sealed class SystemRolePermissionsController(
    IUserService userService,
    ISystemRoleManagement systemRoles,
    RoleCatalog catalog,
    IEnumerable<ISectionPermissions> sections,
    IStringLocalizerFactory localizers) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? role)
    {
        var roles = catalog.Roles
            .Where(r => SystemRoleRules.CarriesPermissionKeys(r.Name))
            .OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (role is not null && !roles.Any(r => string.Equals(r.Name, role, StringComparison.Ordinal)))
            return NotFound();

        var keysByRole = (await systemRoles.GetRolePermissionsAsync())
            .GroupBy(p => p.RoleName, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlySet<string>)g.Select(p => p.PermissionKey).ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);

        var permissions = sections
            .SelectMany(s => s.Permissions)
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p =>
            {
                var localizer = localizers.Create(p.Resource);
                return new PermissionChoice(
                    p.Key, localizer[p.Title].Value, localizer[p.Blurb].Value,
                    p.OwnerKinds.Count == 0 ? "System-wide" : $"Every {string.Join(", ", p.OwnerKinds)}");
            })
            .ToList();

        return View(new SystemRolePermissionsViewModel(roles, permissions, keysByRole, role));
    }

    [HttpPost("")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(string role, List<string> keys)
    {
        if (GetCurrentUserId() is not { } actorId)
            return Unauthorized();

        if (!await systemRoles.SetRolePermissionsAsync(role, keys, actorId))
            return NotFound();

        SetSuccess($"Saved the permissions {catalog.Title(role)} carries.");
        return RedirectToAction(nameof(Index), new { role });
    }
}
