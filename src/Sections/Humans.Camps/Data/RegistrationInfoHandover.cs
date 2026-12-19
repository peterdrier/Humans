
namespace Humans.Camps.Data;

/// <summary>
/// Copies each event's Register page text from City Planning's settings onto Camps' event row, where Camps has never
/// set one. A handover, so every deployment gets it at start-up, before City Planning's column is dropped.
/// </summary>
internal static class RegistrationInfoHandover
{
    internal const string Key = "camps.registration-info-from-city-planning";

    // Null on the Camps row means never set; empty means an admin cleared it, so it is left alone. City Planning's row
    // is the event's own, else a row with no event id of its year, which only the year's earliest event owns.
    private const string Pending = """
        WITH source AS (
            SELECT e."Id" AS event_id, e."EventName" AS event_name,
                (SELECT s."RegistrationInfo" FROM city_settings s
                    WHERE s."EventSettingsId" = e."Id"
                        OR (s."EventSettingsId" IS NULL AND s."Year" = e."Year" AND e."Id" = (
                            SELECT o."Id" FROM settings_events o
                            WHERE o."Year" = e."Year" AND o."Status" <> 'Deleted'
                            ORDER BY o."GateOpeningDate", o."Id" LIMIT 1))
                    ORDER BY s."EventSettingsId" IS NULL, s."Id" LIMIT 1) AS info
            FROM settings_events e
            WHERE e."Status" <> 'Deleted'
                AND NOT EXISTS (SELECT 1 FROM camp_event_settings c
                    WHERE c."EventSettingsId" = e."Id" AND c."RegistrationInfo" IS NOT NULL)),
        pending AS (
            SELECT event_id, event_name, regexp_replace(info, '^\s+|\s+$', '', 'g') AS info
            FROM source
            WHERE info ~ '\S')
        """;

    internal static readonly Handover Handover = new(Key, "Camps",
        "Copy each event's Register page info from City Planning's settings onto the Camps event row",
        "Nothing: start-up runs it on every other deployment",
        $"""
        {Pending}
        SELECT event_id AS "Event id", event_name AS "Event", info AS "Registration info from City Planning"
        FROM pending
        ORDER BY event_name, event_id
        """,
        [
            $"""
            {Pending},
            written AS (
                INSERT INTO camp_event_settings ("EventSettingsId", "RegistrationOpen", "RegistrationInfo")
                SELECT event_id, false, info FROM pending
                ON CONFLICT ("EventSettingsId") DO UPDATE SET "RegistrationInfo" = EXCLUDED."RegistrationInfo"
                RETURNING "EventSettingsId")
            SELECT '{CampsAuditActions.CampRegistrationInfoUpdated.Name}' AS action,
                '{nameof(CampEventSettings)}' AS subject_type, p.event_id AS subject_id,
                'Updated the registration info for ' || p.event_name AS description
            FROM written w
            JOIN pending p ON p.event_id = w."EventSettingsId"
            """,
        ],
        [CampsAuditActions.CampRegistrationInfoUpdated],
        [
            new MigrationStep("Camps", "20261212031634_CampingPlans"),
            new MigrationStep("CityPlanning", "20261205141916_CityPlanningSettingsEventId"),
            new MigrationStep("Settings", "20261112195820_RenameTablesToSectionPrefix"),
        ])
    {
        Retired = true,
    };
}
