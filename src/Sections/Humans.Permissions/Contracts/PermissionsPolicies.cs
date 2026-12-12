namespace Humans.Permissions.Contracts;

/// <summary>Authorization policy names for the Permissions section.</summary>
public static class PermissionsPolicies
{
    /// <summary>RolesAdmin, Board or Admin: the read-only permissions overview at /Permissions/Admin.</summary>
    public const string Read = "PermissionsRead";
}
