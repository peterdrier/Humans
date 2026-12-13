using Humans.Google.Domain;
using NodaTime;
using Humans.Base.Interfaces;

namespace Humans.Google.Services;

internal interface ISyncSettingsService : IApplicationService
{
    Task<IReadOnlyList<SyncServiceSettingsInfo>> GetAllAsync(CancellationToken ct = default);

    Task<SyncMode> GetModeAsync(SyncServiceType serviceType, CancellationToken ct = default);

    /// <summary>Admin only.</summary>
    Task UpdateModeAsync(SyncServiceType serviceType, SyncMode mode, CancellationToken ct = default);
}

internal sealed record SyncServiceSettingsInfo(
    SyncServiceType ServiceType,
    SyncMode SyncMode,
    Instant UpdatedAt,
    Guid? UpdatedByUserId);
