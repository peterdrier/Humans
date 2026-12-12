using Humans.Users.Contracts;
using Humans.Email.Contracts;
using Humans.Notifications.Data;
using Humans.Notifications.Domain;
using Humans.Notifications.Contracts;
using NodaTime;

namespace Humans.Notifications.Services;

/// <summary>Must not inject ITeamService or ISystemRoleService: both inject this.</summary>
internal sealed class NotificationEmitter(
    INotificationRepository repo,
    ICommunicationPreferenceService preferenceService,
    IUserService users,
    IClock clock,
    ILogger<NotificationEmitter> logger) : INotificationEmitter
{
    private static (string Title, string? Body) FitCopyToStorage(string title, string? body)
    {
        if (title.EnumerateRunes().Count() > Notification.TitleMaxLength)
        {
            body = body is null ? title : string.Concat(title, "\n\n", body);
            title = string.Concat(title.EnumerateRunes().Take(Notification.TitleMaxLength - 1)) + "…";
        }
        if (body is not null && body.EnumerateRunes().Count() > Notification.BodyMaxLength)
            body = string.Concat(body.EnumerateRunes().Take(Notification.BodyMaxLength - 1)) + "…";
        return (title, body);
    }

    public async Task SendAsync(
        NotificationSourceDefinition source,
        NotificationClass notificationClass,
        NotificationPriority priority,
        string title,
        IReadOnlyList<Guid> recipientUserIds,
        string? body = null,
        string? actionUrl = null,
        string? actionLabel = null,
        string? targetGroupName = null,
        string? sourceKey = null,
        CancellationToken cancellationToken = default)
    {
        if (source.Retired || (notificationClass == NotificationClass.Actionable &&
            (string.IsNullOrWhiteSpace(sourceKey) || sourceKey.Length > 128 || !string.Equals(sourceKey, sourceKey.Trim(), StringComparison.Ordinal))))
        {
            logger.LogError("Rejected notification from retired source or invalid prompt key for {Source}", source.Name);
            return;
        }

        if (recipientUserIds.Count == 0)
        {
            logger.LogWarning("SendAsync called with empty recipient list for source {Source}",
                source.Name);
            return;
        }

        recipientUserIds = recipientUserIds.Distinct().ToArray();
        var people = await users.GetUserInfosAsync(recipientUserIds, cancellationToken);
        var available = people.Values.Where(person => !person.IsTombstone).ToArray();
        if (available.Length < recipientUserIds.Count)
            logger.LogWarning("Skipping {Count} unavailable notification recipient(s) for source {Source}",
                recipientUserIds.Count - available.Length, source.Name);
        recipientUserIds = available.Select(person => person.Id).Distinct().ToArray();
        if (recipientUserIds.Count == 0) return;

        var now = clock.GetCurrentInstant();
        var category = source.Category;

        var inboxDisabled = notificationClass == NotificationClass.Informational
            ? await preferenceService.GetUsersWithInboxDisabledAsync(recipientUserIds, category, cancellationToken)
            : null;

        (title, body) = FitCopyToStorage(title, body);
        var recipients = recipientUserIds.Where(userId => inboxDisabled?.Contains(userId) != true).ToArray();
        if (recipients.Length == 0)
        {
            logger.LogInformation(
                "SendAsync: all {Count} recipient(s) suppressed notification for source {Source}",
                recipientUserIds.Count, source);
            return;
        }

        var notifications = recipients.Select(userId =>
        {
            var notificationId = Guid.NewGuid();
            return new Notification
            {
                Id = notificationId,
                Title = title,
                Body = body,
                ActionUrl = actionUrl,
                ActionLabel = actionLabel,
                Priority = priority,
                Source = source.Name,
                SourceKey = sourceKey,
                Class = notificationClass,
                TargetGroupName = targetGroupName,
                CreatedAt = now,
                Recipients = [new NotificationRecipient
                {
                    NotificationId = notificationId,
                    UserId = userId,
                }],
            };
        }).ToList();

        await repo.AddRangeAsync(notifications, cancellationToken);

        logger.LogInformation(
            "Dispatched {Source} to {RecipientCount} recipient(s)",
            source.Name, recipients.Length);
    }
}
