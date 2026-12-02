using NodaTime;

namespace Humans.Google.Domain;

/// <summary>A permission-list 404 held until an explicit retry can reach the same Google item.</summary>
internal sealed class DriveSyncRejection
{
    public string FolderId { get; set; } = string.Empty;
    public Instant RejectedAt { get; set; }
}
