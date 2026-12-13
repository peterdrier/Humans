using Humans.Base.Attributes;
using Humans.Base.Interfaces;
using Humans.MailerLite.Services.Dtos;

namespace Humans.MailerLite.Services;

internal interface IMailerLiteAudienceSyncService : IApplicationService
{
    /// <summary>One pass: the MailerLite snapshot and the sync states are each read once.</summary>
    Task<IReadOnlyList<AudienceStats>> ComputeAllStatsAsync(CancellationToken ct = default);

    /// <summary>
    /// Admin, or the system (the scheduled job). Writes the summary audit entry: under the Admin, or under
    /// the job name for the system.
    /// </summary>
    [ExternalWrite]
    Task<AudienceSyncResult> SyncAsync(IMailerLiteAudience audience, CancellationToken ct = default);

    /// <summary>One audience at a time.</summary>
    [ExternalWrite]
    Task<IReadOnlyList<AudienceSyncResult>> SyncAllAsync(CancellationToken ct = default);
}
