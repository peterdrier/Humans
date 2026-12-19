using Humans.Base.Interfaces;
using Humans.Store.Services;

namespace Humans.Store.Data;

/// <summary>
/// Gives each store product and order without an event id the earliest live event of its year. A year with no such
/// event, a legacy <c>Year = 0</c> order and a row already stamped are left alone. Retired: start-up runs it on every
/// deployment.
/// </summary>
internal static class EventIdsHandover
{
    internal const string Key = "store.event-ids";

    // Ties on the gate date fall to the lower id, so every run picks the same event.
    private const string Owner = """
        WITH owner AS (
            SELECT DISTINCT ON (e."Year") e."Year" AS year, e."Id" AS event_id, e."EventName" AS event_name
            FROM settings_events e
            WHERE e."Status" <> 'Deleted'
            ORDER BY e."Year", e."GateOpeningDate", e."Id")
        """;

    internal static readonly Handover Handover = new(Key, "Store",
        "Give every store product and order the event of its year",
        "Nothing: start-up runs it on every other deployment",
        $"""
        {Owner}
        SELECT 'Product' AS "Row", p."Id" AS "Id", p."Year" AS "Year", p."Name" AS "Detail", o.event_name AS "Event"
        FROM store_products p
        JOIN owner o ON o.year = p."Year"
        WHERE p."EventSettingsId" IS NULL
        UNION ALL
        SELECT 'Order', s."Id", s."Year",
            coalesce('Camp season ' || s."CampSeasonId", 'Team ' || s."TeamId"), o.event_name
        FROM store_orders s
        JOIN owner o ON o.year = s."Year"
        WHERE s."EventSettingsId" IS NULL AND s."Year" <> 0
        ORDER BY "Row" DESC, "Year", "Id"
        """,
        [
            $"""
            {Owner},
            products AS (
                UPDATE store_products p SET "EventSettingsId" = o.event_id
                FROM owner o
                WHERE p."EventSettingsId" IS NULL AND p."Year" = o.year
                RETURNING p."Id", p."Year", o.event_name),
            orders AS (
                UPDATE store_orders s SET "EventSettingsId" = o.event_id
                FROM owner o
                WHERE s."EventSettingsId" IS NULL AND s."Year" = o.year AND s."Year" <> 0
                RETURNING s."Id", s."Year", o.event_name)
            SELECT '{StoreAuditActions.StoreEventIdStamped.Name}' AS action,
                '{StoreAuditSubjectTypes.Product}' AS subject_type, "Id" AS subject_id,
                'Filed under ' || event_name || ', the event of its year ' || "Year" AS description
            FROM products
            UNION ALL
            SELECT '{StoreAuditActions.StoreEventIdStamped.Name}', '{StoreAuditSubjectTypes.Order}', "Id",
                'Filed under ' || event_name || ', the event of its year ' || "Year"
            FROM orders
            """,
        ],
        [StoreAuditActions.StoreEventIdStamped],
        [
            new MigrationStep("Store", "20261211151321_DropStorePaymentMethod"),
            new MigrationStep("Settings", "20261112195820_RenameTablesToSectionPrefix"),
        ])
    {
        Retired = true,
    };
}
