using Humans.Audit.Contracts;
using Humans.Base.Interfaces;

namespace Humans.Auth.Data;

/// <summary>
/// Ends every active system role stored under a retired role's name, auditing each as revoked, so role lists and
/// holder counts stop showing them.
/// </summary>
internal static class RetiredRolesHandover
{
    internal const string Key = "auth.end-retired-roles";

    /// <summary>
    /// Frozen: every role name removed outright. Never computed from the catalog: start-up reruns the handover whenever
    /// it finds rows, so a computed list would end any role added later, and a role declared under one of these names
    /// would be ended on every boot.
    /// </summary>
    internal static readonly IReadOnlyList<string> Names = ["FeedbackAdmin", "NoInfoAdmin", "ShiftsNoInfo"];

    // Fixed identifiers from the list above; nothing else reaches the SQL.
    private static readonly string Active = $"""
        a."RoleName" IN ({string.Join(", ", Names.Select(n => $"'{n}'"))})
            AND a."ValidFrom" <= now() AND (a."ValidTo" IS NULL OR a."ValidTo" > now())
        """;

    internal static readonly Handover Handover = new(Key, "Auth",
        $"End active system roles stored under a name no section declares any more ({string.Join(", ", Names)}), auditing each as revoked",
        "Nothing: start-up runs it on every other deployment",
        $"""
        SELECT a."UserId" AS "User", a."RoleName" AS "Stored role", a."ValidFrom" AS "Valid from"
        FROM auth_role_assignments a
        WHERE {Active}
        ORDER BY a."UserId", a."ValidFrom"
        """,
        [
            $"""
            WITH ended AS (
                UPDATE auth_role_assignments a SET "ValidTo" = now()
                WHERE {Active}
                RETURNING a."UserId", a."RoleName")
            SELECT '{AuthAuditActions.RoleRevoked.Name}' AS action, '{AuditSubjectTypes.User}' AS subject_type,
                "UserId" AS subject_id, '''' || "RoleName" || ''' (retired role)' AS description
            FROM ended
            """,
        ],
        [AuthAuditActions.RoleRevoked],
        [new MigrationStep("Auth", "20261113002711_RenameRoleAssignmentsToAuthPrefix")])
    {
        Retired = true,
    };
}
