using Humans.Email.Contracts;
using Humans.Notifications.Contracts;

namespace Humans.Google;

/// <summary>The notification sources this section emits. Names are stored on rows: never change one.</summary>
internal sealed class GoogleNotificationSources : NotificationSourceContributor
{
    /// <summary>Retired: sync failures are in the logs; declared so stored rows still filter and purge.</summary>
    public static readonly NotificationSourceDefinition SyncError = new("SyncError", MessageCategory.System, Retired: true);

    public static readonly NotificationSourceDefinition WorkspaceCredentialsReady = new("WorkspaceCredentialsReady", MessageCategory.System);

    /// <summary>Retired: fixed drift is in the logs; declared so stored rows still filter and purge.</summary>
    public static readonly NotificationSourceDefinition GoogleDriftDetected = new("GoogleDriftDetected", MessageCategory.System, Retired: true);
}
