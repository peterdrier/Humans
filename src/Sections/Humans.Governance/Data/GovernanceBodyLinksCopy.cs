using Humans.Base.Interfaces;
using Humans.Governance.Domain;
using Humans.Governance.Services;

namespace Humans.Governance.Data;

/// <summary>
/// Copies each body's Google group and files from its old system team, once per body, never over a stored row. A SQL
/// copy, so a deployment that never pressed the button still gets it before the team rows are deleted.
/// </summary>
internal static class GovernanceBodyLinksCopy
{
    internal const string Key = "governance.body-links-from-teams";

    private static readonly string Bodies = "(VALUES " + string.Join(", ",
        GovernanceBodyLinksService.TeamIds.Select(b => $"('{b.Key}', '{b.Value}'::uuid)"))
        + ") AS b(body, team_id)";

    internal static readonly SqlCopy FromTeams = new(
        Key, "Governance",
        "Copy the Asociados, Colaboradores and Board teams' Google group address and Google files onto Governance's bodies",
        "The Google links of the three governance system teams, when those teams are deleted",
        $"""
        SELECT b.body AS "Body", coalesce(t."GoogleGroupPrefix", 'no group') AS "Group from Teams",
            (SELECT count(*) FROM google_resources r
                WHERE r."TeamId" = t."Id" AND r."IsActive" AND r."ResourceType" <> 'Group') AS "Google files"
        FROM teams t
        JOIN {Bodies} ON b.team_id = t."Id"
        WHERE NOT EXISTS (SELECT 1 FROM governance_body_links l WHERE l."Body" = b.body)
        ORDER BY b.body
        """,
        [
            // The group address lives on the team; a Group resource row only records the link.
            $"""
            WITH new_links AS (
                INSERT INTO governance_body_links ("Body", "GoogleGroupPrefix", "UpdatedAt")
                SELECT b.body, t."GoogleGroupPrefix", now()
                FROM teams t
                JOIN {Bodies} ON b.team_id = t."Id"
                WHERE NOT EXISTS (SELECT 1 FROM governance_body_links l WHERE l."Body" = b.body)
                RETURNING "Body", "GoogleGroupPrefix"),
            new_files AS (
                INSERT INTO governance_body_files ("Id", "Body", "GoogleId", "ResourceType", "Name", "Url", "PermissionLevel")
                SELECT gen_random_uuid(), n."Body", r."GoogleId", r."ResourceType", r."Name", r."Url", r."DrivePermissionLevel"
                FROM new_links n
                JOIN {Bodies} ON b.body = n."Body"
                JOIN google_resources r ON r."TeamId" = b.team_id
                WHERE r."IsActive" AND r."ResourceType" <> 'Group'
                RETURNING "Body")
            SELECT '{GovernanceAuditActions.GovernanceBodyLinksCopied.Name}' AS action,
                '{GovernanceAuditSubjectTypes.GovernanceBody}' AS subject_type, b.team_id AS subject_id,
                'Copied ' || n."Body" || ' group ''' || coalesce(n."GoogleGroupPrefix", 'none') || ''' and '
                    || (SELECT count(*) FROM new_files f WHERE f."Body" = n."Body")
                    || ' Google file(s) from its system team' AS description
            FROM new_links n
            JOIN {Bodies} ON b.body = n."Body"
            """,
        ],
        ["governance_body_links", "governance_body_files", "teams", "google_resources"],
        [GovernanceAuditActions.GovernanceBodyLinksCopied],
        [
            new MigrationStep("Governance", "20261119160403_GovernanceBodyLinks"),
            new MigrationStep("Teams", "20260811151411_BaselineTeams"),
            new MigrationStep("GoogleIntegration", "20261112195811_RenameTablesToSectionPrefix"),
        ]);
}
