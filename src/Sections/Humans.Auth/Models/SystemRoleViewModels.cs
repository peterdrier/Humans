using Humans.Base.Interfaces;
using Humans.Auth.Contracts;
using Humans.Base.Models;

namespace Humans.Auth.Models;

internal sealed class AdminSystemRoleListViewModel() : PagedListViewModel(50)
{
    public List<AdminSystemRoleViewModel> SystemRoles { get; set; } = [];
    public string? RoleFilter { get; set; }
    public bool ShowInactive { get; set; }
}

internal sealed record AdminSystemRoleViewModel(SystemRoleSummarySnapshot Assignment, bool IsActive);

internal sealed class CreateSystemRoleViewModel
{
    public Guid UserId { get; set; }
    public string RoleName { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public IReadOnlyList<RoleDefinition> AvailableRoles { get; set; } = [];
}

internal sealed record SystemRolePermissionsViewModel(
    IReadOnlyList<RoleDefinition> Roles,
    IReadOnlyList<PermissionChoice> Permissions,
    IReadOnlyDictionary<string, IReadOnlySet<string>> KeysByRole,
    string? SelectedRole)
{
    public bool Carries(string roleName, string key) =>
        KeysByRole.TryGetValue(roleName, out var keys) && keys.Contains(key);
}

internal sealed record PermissionChoice(string Key, string Title, string Blurb, string AppliesTo);

/// <summary>Whether a role assignment is running, shown as a badge.</summary>
internal enum RoleTerm
{
    Active,
    Ended,
}
