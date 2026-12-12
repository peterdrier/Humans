namespace Humans.Auth.Services;

/// <summary>One permission key a system role carries, under the role's current name.</summary>
internal sealed record SystemRolePermissionRow(Guid Id, string RoleName, string PermissionKey);
