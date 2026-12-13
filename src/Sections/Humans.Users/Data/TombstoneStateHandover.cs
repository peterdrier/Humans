using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Users.Data;

/// <summary>
/// Stores Deleted or Merged on accounts whose columns record that tombstone but whose state doesn't: rows from before
/// every write stored its state, which the column checks retired in peterdrier/Humans#2878 used to catch. A handover,
/// so a deployment that never pressed the button still gets it once retired.
/// </summary>
internal static class TombstoneStateHandover
{
    internal const string Key = "users.tombstone-state";

    // The columns the retired checks read: the minted @deleted.local address is an erasure, merge columns or the
    // @merged.local address a merge, and any other .local address, raw or resolved, an erasure.
    private const string Targets = """
        WITH resolved AS (
            SELECT u."Id", u."State", u."Email" AS legacy_email, u."MergedAt", u."MergedToUserId",
                COALESCE((SELECT e."Email" FROM user_emails e WHERE e."UserId" = u."Id" AND e."IsVerified"
                    ORDER BY e."IsNotificationTarget" DESC, lower(e."Email") LIMIT 1), u."Email") AS email
            FROM users u
            WHERE u."State" NOT IN ('Deleted', 'Merged')),
        target AS (
            SELECT r.*, CASE
                WHEN r.legacy_email ILIKE '%@deleted.local' THEN 'Deleted'
                WHEN r."MergedAt" IS NOT NULL OR r."MergedToUserId" IS NOT NULL
                    OR r.legacy_email ILIKE '%@merged.local' THEN 'Merged'
                WHEN r.legacy_email ILIKE '%.local' OR r.email ILIKE '%.local' THEN 'Deleted'
            END AS becomes
            FROM resolved r)
        """;

    private static readonly MigrationStep UsersHead = new("Users", "20261206153347_DropUserProfilePictureUrl");

    internal static readonly Handover Handover = new(Key, "Users",
        "Store Deleted or Merged on accounts whose columns record that tombstone but whose state doesn't",
        "Nothing: once production reports done it is marked Retired, so start-up runs it on every other deployment",
        $"""
        {Targets}
        SELECT "Id" AS "User", "State", becomes AS "Becomes", legacy_email AS "Legacy User.Email",
            email AS "Resolved email", "MergedToUserId" AS "Merged into"
        FROM target
        WHERE becomes IS NOT NULL
        ORDER BY "Id"
        """,
        [
            $"""
            {Targets},
            changed AS (
                UPDATE users u SET "State" = t.becomes
                FROM target t
                WHERE u."Id" = t."Id" AND t.becomes IS NOT NULL
                RETURNING u."Id", t."State" AS was, t.becomes)
            SELECT '{UsersAuditActions.TombstoneStateRecorded.Name}' AS action, '{AuditSubjectTypes.User}' AS subject_type,
                "Id" AS subject_id, 'State ' || was || ' stored as ' || becomes || ', the tombstone its columns held' AS description
            FROM changed
            """,
        ],
        [UsersAuditActions.TombstoneStateRecorded],
        [UsersHead])
    {
        Reload = ReloadAsync,
    };

    /// <summary>The statement bypasses the UserInfo cache.</summary>
    private static Task ReloadAsync(IServiceProvider services, CancellationToken ct)
    {
        services.GetRequiredService<CachingUserService>().Clear();
        return Task.CompletedTask;
    }
}
