using Humans.Audit.Contracts;
using Humans.Base.Interfaces;

namespace Humans.Tickets.Data;

/// <summary>
/// Gives each participation record written before events had ids the event of its year: the earliest by gate opening,
/// deleted ones aside. Records of a year with no such event stay unstamped. Start-up runs it wherever rows are left
/// to move.
/// </summary>
internal static class EventIdsHandover
{
    internal const string Key = "tickets.event-ids";

    // Reads Settings' events table: the one cross-section read the copy needs.
    private const string Targets = """
        WITH year_event AS (
            SELECT DISTINCT ON (e."Year") e."Year", e."Id", e."EventName"
            FROM settings_events e
            WHERE e."Status" <> 'Deleted'
            ORDER BY e."Year", e."GateOpeningDate", e."Id"),
        target AS (
            SELECT ep."Id", ep."UserId", ep."Year", y."Id" AS event_id, y."EventName"
            FROM ticket_event_participations ep
            JOIN year_event y ON y."Year" = ep."Year"
            WHERE ep."EventSettingsId" IS NULL)
        """;

    internal static readonly Handover Handover = new(Key, "Tickets",
        "Give every participation record the event of its year",
        "Nothing: start-up runs it on every other deployment",
        $"""
        {Targets}
        SELECT "Id" AS "Record", "UserId" AS "User", "Year", "EventName" AS "Event", event_id AS "Event id"
        FROM target
        ORDER BY "Year", "UserId", "Id"
        """,
        [
            $"""
            {Targets},
            changed AS (
                UPDATE ticket_event_participations ep SET "EventSettingsId" = t.event_id
                FROM target t
                WHERE ep."Id" = t."Id"
                RETURNING ep."UserId", ep."Year", t."EventName")
            SELECT '{TicketsAuditActions.ParticipationEventStamped.Name}' AS action,
                '{AuditSubjectTypes.User}' AS subject_type, "UserId" AS subject_id,
                'Participation of ' || "Year" || ' given the event ' || "EventName" AS description
            FROM changed
            """,
        ],
        [TicketsAuditActions.ParticipationEventStamped],
        [
            new MigrationStep("Tickets", "20261205212818_TicketParticipationEventId"),
            new MigrationStep("Settings", "20261112195820_RenameTablesToSectionPrefix"),
        ])
    {
        Retired = true,
    };
}
