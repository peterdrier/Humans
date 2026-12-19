namespace Humans.Notifications.Contracts;

public enum NotificationClass
{
    /// <summary>Personal news, suppressed by the recipient's InboxEnabled preference.</summary>
    Informational = 0,

    /// <summary>Always delivered. Acknowledgement leaves the underlying work open.</summary>
    Actionable = 1,
}
