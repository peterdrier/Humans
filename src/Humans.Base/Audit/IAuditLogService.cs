using Humans.Base.Interfaces;

namespace Humans.Audit.Contracts;

/// <summary>
/// Call after the business transaction commits. Each <c>LogAsync</c> saves at once and is best-effort: a failure is logged,
/// never thrown, so audit never breaks the operation. Reads are on the AuditLog section's <c>IAuditViewerService</c>.
/// A description may carry personal data only of the subject; name anyone else through <c>targetId</c>
/// (<c>memory/code/audit-pii-subject-allowed.md</c>).
/// </summary>
public interface IAuditLogService : IApplicationService
{
    /// <summary>
    /// Attributed to the current caller: the signed-in person, else the system caller's name.
    /// Throws <see cref="InvalidOperationException"/> when there is neither: an audited action always has an actor.
    /// </summary>
    Task LogAsync(AuditActionDefinition action, string subjectType, Guid subjectId, string description);

    /// <inheritdoc cref="LogAsync(AuditActionDefinition, string, Guid, string)" />
    Task LogAsync(AuditActionDefinition action, string subjectType, Guid subjectId, string description,
        Guid? targetId, string? targetType);

    /// <summary>For a background job: no actor.</summary>
    Task LogAsync(AuditActionDefinition action, string subjectType, Guid subjectId,
        string description, string jobName,
        Guid? targetId = null, string? targetType = null);

    Task LogAsync(AuditActionDefinition action, string subjectType, Guid subjectId,
        string description, Guid actorUserId,
        Guid? targetId = null, string? targetType = null);
}
