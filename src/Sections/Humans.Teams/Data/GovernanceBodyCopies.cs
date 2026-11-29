using Humans.Audit.Contracts;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Teams.Domain;
using Humans.Teams.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Teams.Data;

/// <summary>
/// Winds down the Asociados, Colaboradores and Board teams now that Governance runs those bodies. SQL copies, so a
/// deployment that never pressed the button still gets them before the team rows are deleted.
/// </summary>
internal static class GovernanceBodyCopies
{
    internal const string RetireKey = "teams.retire-governance-bodies";
    internal const string RemoveRolesKey = "teams.remove-governance-body-roles";

    private static readonly string Ids =
        string.Join(", ", TeamService.GovernanceBodyTeamIds.Order().Select(id => $"'{id}'"));

    private static readonly MigrationStep Baseline = new("Teams", "20260811151411_BaselineTeams");

    internal static readonly IReadOnlyList<SqlCopy> All =
    [
        new(RetireKey, "Teams",
            "Deactivate the Asociados, Colaboradores and Board teams, ending their memberships, now that Governance runs those bodies",
            "The three governance system teams, when their rows are deleted",
            $"""
            SELECT t."Name" AS "Team",
                (SELECT count(*) FROM team_members m WHERE m."TeamId" = t."Id" AND m."LeftAt" IS NULL) AS "Active members"
            FROM teams t
            WHERE t."Id" IN ({Ids}) AND t."IsActive"
            ORDER BY t."Name"
            """,
            [
                $"""
                WITH retired AS (
                    UPDATE teams SET "IsActive" = false, "UpdatedAt" = now()
                    WHERE "Id" IN ({Ids}) AND "IsActive"
                    RETURNING "Id", "Name"),
                closed AS (
                    UPDATE team_members m SET "LeftAt" = now()
                    FROM retired r
                    WHERE m."TeamId" = r."Id" AND m."LeftAt" IS NULL
                    RETURNING m."TeamId", m."UserId", r."Name")
                SELECT DISTINCT '{TeamsAuditActions.TeamMemberRemoved.Name}' AS action, '{nameof(Team)}' AS subject_type,
                    "TeamId" AS subject_id, 'Membership ended when ' || "Name" || ' was deactivated' AS description,
                    '{AuditSubjectTypes.User}' AS target_type, "UserId" AS target_id
                FROM closed
                """,
            ],
            ["teams", "team_members"],
            [TeamsAuditActions.TeamMemberRemoved],
            [Baseline])
        {
            Reload = ReloadAsync,
        },
        new(RemoveRolesKey, "Teams",
            "Delete the role slots left on the Asociados, Colaboradores and Board teams, so the teams themselves can be deleted",
            "The three governance system teams' role slots, when their rows are deleted",
            $"""
            SELECT t."Name" AS "Team", d."Name" AS "Role",
                (SELECT count(*) FROM team_role_assignments a WHERE a."TeamRoleDefinitionId" = d."Id") AS "Filled slots"
            FROM team_role_definitions d
            JOIN teams t ON t."Id" = d."TeamId"
            WHERE d."TeamId" IN ({Ids})
            ORDER BY t."Name", d."Name"
            """,
            [
                $"""
                WITH picked AS (
                    SELECT a."Id", d."Id" AS definition_id, d."Name" AS role, t."Name" AS team, m."UserId" AS user_id
                    FROM team_role_assignments a
                    JOIN team_role_definitions d ON d."Id" = a."TeamRoleDefinitionId"
                    JOIN team_members m ON m."Id" = a."TeamMemberId"
                    JOIN teams t ON t."Id" = d."TeamId"
                    WHERE d."TeamId" IN ({Ids})),
                gone AS (
                    DELETE FROM team_role_assignments a USING picked p WHERE a."Id" = p."Id"
                    RETURNING p.definition_id, p.role, p.team, p.user_id)
                SELECT DISTINCT '{TeamsAuditActions.TeamRoleUnassigned.Name}' AS action,
                    '{nameof(TeamRoleDefinition)}' AS subject_type, definition_id AS subject_id,
                    'Unassigned from role ''' || role || ''' in ' || team || ' before the team was deleted' AS description,
                    '{AuditSubjectTypes.User}' AS target_type, user_id AS target_id
                FROM gone
                """,
                $"""
                WITH picked AS (
                    SELECT d."Id", d."Name" AS role, t."Id" AS team_id, t."Name" AS team
                    FROM team_role_definitions d
                    JOIN teams t ON t."Id" = d."TeamId"
                    WHERE d."TeamId" IN ({Ids})),
                gone AS (
                    DELETE FROM team_role_definitions d USING picked p WHERE d."Id" = p."Id"
                    RETURNING p."Id", p.role, p.team_id, p.team)
                SELECT '{TeamsAuditActions.TeamRoleDefinitionDeleted.Name}' AS action,
                    '{nameof(TeamRoleDefinition)}' AS subject_type, "Id" AS subject_id,
                    'Role definition ''' || role || ''' deleted from team ' || team || ' before the team was deleted' AS description,
                    '{nameof(Team)}' AS target_type, team_id AS target_id
                FROM gone
                """,
            ],
            ["teams", "team_members", "team_role_assignments", "team_role_definitions"],
            [TeamsAuditActions.TeamRoleUnassigned, TeamsAuditActions.TeamRoleDefinitionDeleted],
            [Baseline])
        {
            Reload = ReloadAsync,
        },
    ];

    /// <summary>The statements bypass the team cache.</summary>
    private static Task ReloadAsync(IServiceProvider services, CancellationToken ct)
    {
        services.GetRequiredService<ITeamManagementService>().InvalidateActiveTeamsCache();
        return Task.CompletedTask;
    }
}
