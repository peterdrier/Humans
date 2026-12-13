using Humans.Email.Contracts;
using Humans.Notifications.Contracts;

namespace Humans.Issues;

/// <summary>The notification sources this section emits. Names are stored on rows: never change one.</summary>
internal sealed class IssuesNotificationSources : NotificationSourceContributor
{
    public static readonly NotificationSourceDefinition IssueComment = new("IssueComment", MessageCategory.System, Retired: true);

    /// <summary>Notifies the reporter and assignee.</summary>
    public static readonly NotificationSourceDefinition IssueStatusChanged = new("IssueStatusChanged", MessageCategory.System, Retired: true);

    public static readonly NotificationSourceDefinition IssueAssigned = new("IssueAssigned", MessageCategory.System, Retired: true);

    /// <summary>Notifies admins and the section's role-holders.</summary>
    public static readonly NotificationSourceDefinition IssueSubmitted = new("IssueSubmitted", MessageCategory.System, Retired: true);
    public static readonly NotificationSourceDefinition IssueAssignmentPrompt = new("IssueAssignmentPrompt", MessageCategory.System);
    public static readonly NotificationSourceDefinition IssueDecisionNotice = new("IssueDecisionNotice", MessageCategory.System);

    internal static string Key(Guid issueId) => issueId.ToString();
}
