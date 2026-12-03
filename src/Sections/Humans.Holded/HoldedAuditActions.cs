using Humans.Audit.Contracts;

namespace Humans.Holded;

internal sealed class HoldedAuditActions : AuditActionContributor
{
    public const string SyncSubjectType = "HoldedSync";

    public static readonly AuditActionDefinition HoldedNightlySyncSkipped =
        new("HoldedNightlySyncSkipped", AuditKept.RetentionPeriod);
}
