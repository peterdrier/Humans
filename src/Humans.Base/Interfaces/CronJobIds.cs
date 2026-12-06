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
        ], StringComparer.Ordinal);
}
