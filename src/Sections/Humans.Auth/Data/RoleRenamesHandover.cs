using Humans.Audit.Contracts;
using Humans.Base.Interfaces;

namespace Humans.Auth.Data;

/// <summary>
/// Rewrites system roles stored under a role's old name to its current one, ended rows included, so history reads
/// under the current name.
/// </summary>
internal static class RoleRenamesHandover
{
    internal const string Key = "auth.role-renames";

    /// <summary>
    /// Frozen: never read from the catalog, so a later rename brings its own handover. No role may be declared under a
    /// former name: start-up would rewrite its rows on every boot. auth_role_permissions postdates every rename here.
    /// </summary>
    internal static readonly IReadOnlyList<(string Former, string Current)> Renames =
    [
        ("HumanAdmin", "UsersAdmin"),
        ("CampAdmin", "CampsAdmin"),
        ("TicketAdmin", "TicketsAdmin"),
        ("VolunteerCoordinator", "ShiftsAdmin"),
        ("EETeamAdmin", "EarlyEntryAdmin"),
        ("ConsentCoordinator", "ConsentAdmin"),
    ];

    // Fixed identifiers from the list above; nothing else reaches the SQL.
    private static readonly string RenamesTable = $"""
        renames AS (
            SELECT * FROM (VALUES {string.Join(", ", Renames.Select(r => $"('{r.Former}', '{r.Current}')"))})
                AS v(stored, current_name))
        """;

    internal static readonly Handover Handover = new(Key, "Auth",
        $"Rewrite system roles stored under a former role name ({string.Join(", ", Renames.Select(r => r.Former))}) to the current name",
        "Nothing: start-up runs it on every other deployment",
        $"""
        WITH {RenamesTable}
        SELECT a."UserId" AS "User", a."RoleName" AS "Stored role", r.current_name AS "Current role",
            coalesce(a."ValidTo"::text, 'open') AS "Valid to"
        FROM auth_role_assignments a
        JOIN renames r ON r.stored = a."RoleName"
        ORDER BY a."UserId", a."ValidFrom"
        """,
        [
            $"""
            WITH {RenamesTable},
            changed AS (
                UPDATE auth_role_assignments a SET "RoleName" = r.current_name
                FROM renames r
                WHERE a."RoleName" = r.stored
                RETURNING a."UserId", r.stored, r.current_name)
            SELECT '{AuthAuditActions.RoleRenamed.Name}' AS action, '{AuditSubjectTypes.User}' AS subject_type,
                "UserId" AS subject_id, 'Role ''' || stored || ''' stored as ''' || current_name || '''' AS description
            FROM changed
            """,
        ],
        [AuthAuditActions.RoleRenamed],
        [new MigrationStep("Auth", "20261113002711_RenameRoleAssignmentsToAuthPrefix")])
    {
        Retired = true,
    };
}
