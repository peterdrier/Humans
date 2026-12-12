namespace Humans.Auth.Domain;

/// <summary>A permission key a system role carries: everyone holding the role holds it on every owner.</summary>
internal sealed class SystemRolePermission
{
    public Guid Id { get; init; }

    public string RoleName { get; init; } = string.Empty;

    public string PermissionKey { get; init; } = string.Empty;
}
