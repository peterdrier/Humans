using Humans.Audit.Contracts;

namespace Humans.Cron;

/// <summary>The audit actions Cron writes. Names are stored on audit rows: never rename one.</summary>
internal sealed class CronAuditActions : AuditActionContributor
{
    /// <summary>An admin ran a job outside its schedule; a job can delete members' data.</summary>
    public static readonly AuditActionDefinition CronJobRunByHand = new("CronJobRunByHand", AuditKept.Forever);
}
