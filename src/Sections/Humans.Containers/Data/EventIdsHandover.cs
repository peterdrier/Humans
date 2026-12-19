using Humans.Base.Interfaces;
using Humans.Containers.Services;

namespace Humans.Containers.Data;

/// <summary>
/// Gives each placement written before events had ids the event of its year: the earliest by gate opening, deleted
/// ones aside. Placements of a year with no such event stay unstamped. Start-up runs it wherever rows are left to move.
/// </summary>
internal static class EventIdsHandover
{
    internal const string Key = "containers.event-ids";

    // Reads Settings' events table: the one cross-section read the copy needs.
    private const string Targets = """
        WITH year_event AS (
            SELECT DISTINCT ON (e."Year") e."Year", e."Id", e."EventName"
            FROM settings_events e
            WHERE e."Status" <> 'Deleted'
            ORDER BY e."Year", e."GateOpeningDate", e."Id"),
        target AS (
            SELECT p."ContainerId", p."Year", y."Id" AS event_id, y."EventName"
            FROM container_placements p
            JOIN year_event y ON y."Year" = p."Year"
            WHERE p."EventSettingsId" IS NULL)
        """;

    internal static readonly Handover Handover = new(Key, "Containers",
        "Give every container placement the event of its year",
        "Nothing: start-up runs it on every other deployment",
        $"""
        {Targets}
        SELECT "ContainerId" AS "Container", "Year", "EventName" AS "Event", event_id AS "Event id"
        FROM target
        ORDER BY "Year", "ContainerId"
        """,
        [
            $"""
            {Targets},
            changed AS (
                UPDATE container_placements p SET "EventSettingsId" = t.event_id
                FROM target t
                WHERE p."ContainerId" = t."ContainerId" AND p."Year" = t."Year"
                RETURNING p."ContainerId", p."Year", t."EventName")
            SELECT '{ContainersAuditActions.ContainerPlacementEventStamped.Name}' AS action,
                '{ContainersAuditSubjectTypes.ContainerPlacement}' AS subject_type, "ContainerId" AS subject_id,
                'Placement of ' || "Year" || ' given the event ' || "EventName" AS description,
                '{ContainersAuditSubjectTypes.Container}' AS target_type, "ContainerId" AS target_id
            FROM changed
            """,
        ],
        [ContainersAuditActions.ContainerPlacementEventStamped],
        [
            new MigrationStep("Containers", "20261205141918_ContainerPlacementEventId"),
            new MigrationStep("Settings", "20261112195820_RenameTablesToSectionPrefix"),
        ])
    {
        Retired = true,
    };
}
