using NodaTime;

namespace Humans.Consent.Services;

internal sealed record AdminLegalDocumentListItem(
    Guid Id,
    string Name,
    string TeamName,
    bool IsRequired,
    bool IsActive,
    int GracePeriodDays,
    string? CurrentVersion,
    Instant? LastSyncedAt);
