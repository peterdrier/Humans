using Humans.Audit.Contracts;
using Humans.Base.Interfaces;

namespace Humans.Users.Data;

/// <summary>
/// Dismisses merge requests left from before merges were self-service: removes each one's pending email and marks it
/// rejected; the accounts are untouched. A handover, so every deployment gets it at start-up.
/// </summary>
internal static class LeftoverMergeRequestsHandover
{
    internal const string Key = "users.leftover-merge-requests";

    private const string DismissedNote = "Dismissed: merges are self-service now.";

    // No operator acts at start-up, so a dismissed request names no resolver.
    internal static readonly Handover Handover = new(Key, "Users",
        "Dismiss merge requests left from before merges were self-service: removes each pending email, the accounts are untouched",
        "Nothing: start-up runs it on every other deployment",
        $"""
        SELECT "Email" AS "Address", "TargetUserId" AS "Asked by", "SourceUserId" AS "Already on", "CreatedAt" AS "Asked"
        FROM user_account_merge_requests
        WHERE "Status" = '{nameof(AccountMergeRequestStatus.Pending)}'
        ORDER BY "CreatedAt", "Id"
        """,
        [
            $"""
            WITH pending AS (
                SELECT "Id", "PendingEmailId" FROM user_account_merge_requests
                WHERE "Status" = '{nameof(AccountMergeRequestStatus.Pending)}'),
            removed AS (
                DELETE FROM user_emails e USING pending p WHERE e."Id" = p."PendingEmailId"
                RETURNING e."Id"),
            rejected AS (
                UPDATE user_account_merge_requests r
                SET "Status" = '{nameof(AccountMergeRequestStatus.Rejected)}', "ResolvedAt" = now(),
                    "ResolvedByUserId" = NULL, "AdminNotes" = '{DismissedNote}'
                FROM pending p
                WHERE r."Id" = p."Id"
                RETURNING r."Id", r."Email", r."TargetUserId", r."SourceUserId")
            SELECT '{UsersAuditActions.AccountMergeRejected.Name}' AS action, '{nameof(AccountMergeRequest)}' AS subject_type,
                "Id" AS subject_id,
                'Rejected merge request for email ' || "Email" || ' (target: ' || "TargetUserId" || ', source: '
                    || "SourceUserId" || ')' AS description,
                '{AuditSubjectTypes.User}' AS target_type, "TargetUserId" AS target_id
            FROM rejected
            """,
        ],
        [UsersAuditActions.AccountMergeRejected],
        [new MigrationStep("Users", "20261206153347_DropUserProfilePictureUrl")])
    {
        Retired = true,
    };
}
