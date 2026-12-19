using Humans.Audit.Contracts;

namespace Humans.Auth;

/// <summary>The audit actions Auth writes. Names are stored on audit rows: never rename one.</summary>
internal sealed class AuthAuditActions : AuditActionContributor
{
    public static readonly AuditActionDefinition RoleAssigned = new("RoleAssigned", AuditKept.Forever, Verb: "assigned role to", DescriptionIsTail: true, QuickFilter: "Roles");

    public static readonly AuditActionDefinition RoleRevoked = new("RoleRevoked", AuditKept.Forever, Verb: "revoked role for", DescriptionIsTail: true);

    // Written by the auth.role-renames handover: a stored role name rewritten to its role's current name.
    public static readonly AuditActionDefinition RoleRenamed = new("SystemRoleRenamed", AuditKept.Forever);

    public static readonly AuditActionDefinition RolePermissionAdded = new("SystemRolePermissionAdded", AuditKept.Forever);

    public static readonly AuditActionDefinition RolePermissionRemoved = new("SystemRolePermissionRemoved", AuditKept.Forever);

    // Retired: the name revocations were stored under before "end" became "revoke"; declared so those rows keep their verb.
    public static readonly AuditActionDefinition RoleEnded = new("RoleEnded", AuditKept.Forever, Verb: "revoked role for", DescriptionIsTail: true);
}
