using Humans.Audit.Contracts;

namespace Humans.LLMs;

/// <summary>The audit actions LLMs writes. Names are stored on audit rows: never rename one.</summary>
internal sealed class LLMsAuditActions : AuditActionContributor
{
    public static readonly AuditActionDefinition LLMsDefaultModelChanged = new("LLMsDefaultModelChanged", AuditKept.Forever);
}
