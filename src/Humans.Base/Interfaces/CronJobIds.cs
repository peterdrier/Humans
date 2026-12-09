using System.Collections.Frozen;

namespace Humans.Base.Interfaces;

/// <summary>
/// The contributed jobs the Cron section runs; Hangfire runs every other one and skips these. A job id is in exactly
/// one scheduler. Goes away with Hangfire, once every job has moved.
/// </summary>
public static class CronJobIds
{
    public static readonly FrozenSet<string> All = FrozenSet.ToFrozenSet(
        [
            "cron-runs-prune", "llm-calls-prune", "notifications-cleanup",
            "agent-conversation-retention", "backdoor-oauth-prune", "email-outbox-cleanup", "issues-cleanup",
            "settings-retention-period",
            "holded-sync", "expense-recon", "pleo-sync", "stripe-mirror-sync", "budget-ticketing-sync",
            "sepa-bank-booking", "expenses-holded-outbox",
            "tickets-checkout-reconcile", "tickets-checkout-recon", "tickets-resale-refund-batch",
            "tickets-event-erasure",
            "users-account-deletions", "users-suspend-non-compliant",
            "consent-legal-document-sync", "consent-reconsent-reminders",
            "governance-membership-tier-expiry", "governance-term-renewal-reminder", "governance-assembly-vote-lapse",
            "teams-system-sync", "google-resource-reconciliation", "google-sync-outbox-process", "monitor-drive-activity",
            "surveys-reminder", "preapprovals-reminders", "workgroups-rhythm",
            "mailerlite-audience-sync", "email-outbox-process", "tickets-vendor-sync",
        ], StringComparer.Ordinal);
}
