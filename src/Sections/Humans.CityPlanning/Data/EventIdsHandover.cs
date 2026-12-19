using Humans.Base.Interfaces;
using Humans.CityPlanning.Domain;

namespace Humans.CityPlanning.Data;

/// <summary>
/// Gives each settings row written before events had ids the event of its year: the earliest by gate opening, deleted
/// ones aside. Rows of a year with no such event stay unstamped. Start-up runs it wherever rows are left to move.
/// </summary>
internal static class EventIdsHandover
{
    internal const string Key = "city-planning.event-ids";

    // Reads Settings' events table: the one cross-section read the copy needs.
    private const string Targets = """
        WITH year_event AS (
            SELECT DISTINCT ON (e."Year") e."Year", e."Id", e."EventName"
            FROM settings_events e
            WHERE e."Status" <> 'Deleted'
            ORDER BY e."Year", e."GateOpeningDate", e."Id"),
        target AS (
            SELECT s."Id", s."Year", y."Id" AS event_id, y."EventName"
            FROM city_settings s
            JOIN year_event y ON y."Year" = s."Year"
            WHERE s."EventSettingsId" IS NULL)
        """;

    internal static readonly Handover Handover = new(Key, "City Planning",
        "Give every city planning settings row the event of its year",
        "Nothing: start-up runs it on every other deployment",
        $"""
        {Targets}
        SELECT "Id" AS "Row", "Year", "EventName" AS "Event", event_id AS "Event id"
        FROM target
        ORDER BY "Year", "Id"
        """,
        [
            $"""
            {Targets},
            changed AS (
                UPDATE city_settings s SET "EventSettingsId" = t.event_id
                FROM target t
                WHERE s."Id" = t."Id"
                RETURNING s."Id", s."Year", t."EventName")
            SELECT '{CityPlanningAuditActions.CityPlanningSettingsEventStamped.Name}' AS action,
                '{nameof(CityPlanningSettings)}' AS subject_type, "Id" AS subject_id,
                'Settings row of ' || "Year" || ' given the event ' || "EventName" AS description
            FROM changed
            """,
        ],
        [CityPlanningAuditActions.CityPlanningSettingsEventStamped],
        [
            new MigrationStep("CityPlanning", "20261205141916_CityPlanningSettingsEventId"),
            new MigrationStep("Settings", "20261112195820_RenameTablesToSectionPrefix"),
        ])
    {
        Retired = true,
    };
}
