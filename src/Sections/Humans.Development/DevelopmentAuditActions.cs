using Humans.Audit.Contracts;

namespace Humans.Development;

/// <summary>The audit actions Development writes. Names are stored on audit rows: never rename one.</summary>
internal sealed class DevelopmentAuditActions : AuditActionContributor
{
    public static readonly AuditActionDefinition ContactDetailsScrubbed =
        new("ContactDetailsScrubbed", AuditKept.RetentionPeriod);
}
