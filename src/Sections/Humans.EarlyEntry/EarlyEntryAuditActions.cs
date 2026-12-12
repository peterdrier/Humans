using Humans.Audit.Contracts;

namespace Humans.EarlyEntry;

/// <summary>The audit actions Early Entry writes. Names are stored on audit rows: never rename one.</summary>
internal sealed class EarlyEntryAuditActions : AuditActionContributor
{
    public static readonly AuditActionDefinition EarlyEntryRosterExported = new("EarlyEntryRosterExported", AuditKept.Forever);
}
