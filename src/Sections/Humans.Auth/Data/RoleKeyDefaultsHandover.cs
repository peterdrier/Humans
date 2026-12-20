using Humans.Auth.Services;
using Humans.Base.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Auth.Data;

/// <summary>
/// Copies the system roles each permission lists in code (<c>Permission.AdminRoles</c>) into the keys those roles
/// carry as data, so nobody loses access the day the code list is deleted (peterdrier/Humans#3084). It only adds: a
/// role keeps every key it already carries. Admin and Board are left out, since both stay in code.
/// </summary>
internal static class RoleKeyDefaultsHandover
{
    internal const string Key = "auth.role-keys-from-code-defaults";

    /// <summary>
    /// The code defaults as they stood on 2026-12-19, written out: this list has to outlive the parameter it was read
    /// from. While <c>AdminRoles</c> exists, <c>RoleKeyDefaultsTests</c> keeps the two equal.
    /// </summary>
    internal static readonly IReadOnlyList<(string Role, string PermissionKey)> Defaults =
    [
        ("EarlyEntryAdmin", "EarlyEntry.Manage"),
        ("EarlyEntryAdmin", "EarlyEntry.View"),
        ("FinanceAdmin", "Budget.Manage"),
        ("FinanceAdmin", "Expenses.Manage"),
        ("ShiftsAdmin", "Shifts.Manage"),
        ("StoreAdmin", "Store.Manage"),
        ("SurveysAdmin", "Surveys.Manage"),
        ("SurveysAdmin", "Surveys.View"),
        ("TasksAdmin", "Tasks.Manage"),
        ("TeamsAdmin", "EarlyEntry.Manage"),
        ("TeamsAdmin", "Google.Manage"),
        ("TeamsAdmin", "Store.Manage"),
        ("TeamsAdmin", "Teams.Manage"),
    ];

    private static readonly string Missing = $"""
        FROM (VALUES {string.Join(", ", Defaults.Select(d => $"('{d.Role}', '{d.PermissionKey}')"))}) AS d(role, key)
        WHERE NOT EXISTS (
            SELECT 1 FROM auth_role_permissions p WHERE p."RoleName" = d.role AND p."PermissionKey" = d.key)
        """;

    internal static readonly Handover FromCode = new(
        Key, "Auth",
        "Tick onto each system role the permission keys it holds today through the code defaults (Admin and Board excepted), keeping every key a role already carries",
        "Permission.AdminRoles and every section's use of it",
        $"""
        SELECT d.role AS "System role", d.key AS "Permission key to add"
        {Missing}
        ORDER BY d.role, d.key
        """,
        [
            $"""
            WITH added AS (
                INSERT INTO auth_role_permissions ("Id", "RoleName", "PermissionKey")
                SELECT gen_random_uuid(), d.role, d.key
                {Missing}
                RETURNING "RoleName", "PermissionKey")
            SELECT '{AuthAuditActions.RolePermissionAdded.Name}' AS action,
                '{SystemRoleService.RolePermissionSubject}' AS subject_type,
                '{Guid.Empty}'::uuid AS subject_id,
                '''' || a."PermissionKey" || ''' added to system role ''' || a."RoleName"
                    || ''', which held it through the code default' AS description
            FROM added a
            """,
        ],
        [AuthAuditActions.RolePermissionAdded],
        [new MigrationStep("Auth", "20261211233028_AddSystemRolePermissions")])
    {
        Reload = (services, _) =>
        {
            services.GetRequiredService<CachingSystemRoleService>().ReloadRolePermissions();
            return Task.CompletedTask;
        },
    };
}
