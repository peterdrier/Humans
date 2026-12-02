using Humans.Notifications.Data;
using Humans.Notifications.Services;
using AwesomeAssertions;
using Humans.Notifications.Domain;
using Humans.Notifications.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Notifications.Tests.Services;

public class NotificationInboxServiceTests : IDisposable
{
    private readonly NotificationsDbContext _dbContext;
    private readonly FakeClock _clock;
    private readonly NotificationInboxService _service;
    private readonly Guid _userId = Guid.NewGuid();

    public NotificationInboxServiceTests()
    {
        var options = TestDbOptions.InMemory<NotificationsDbContext>();

        _dbContext = new NotificationsDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 4, 1, 12, 0));
        var repo = new NotificationRepository(new TestDbContextFactory<NotificationsDbContext>(options));

        _service = new NotificationInboxService(repo, TestSources.Registry, _clock);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<Notification> CreateNotificationAsync(
        NotificationClass cls = NotificationClass.Informational,
        NotificationSourceDefinition? source = null,
        Instant? resolvedAt = null,
        Guid? resolvedByUserId = null)
    {
        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            Title = "Test Notification",
            Body = "Test body",
            ActionUrl = "/test",
            Priority = NotificationPriority.Normal,
            Source = (source ?? TestSources.TeamUpdate).Name,
            Class = cls,
            CreatedAt = _clock.GetCurrentInstant(),
            ResolvedAt = resolvedAt,
            ResolvedByUserId = resolvedByUserId,
        };

        notification.Recipients.Add(new NotificationRecipient
        {
            NotificationId = notification.Id,
            UserId = _userId,
        });

        _dbContext.Notifications.Add(notification);
        await _dbContext.SaveChangesAsync();
        return notification;
    }

    [HumansFact]
    public async Task ContributeForUserAsync_ExportsOnlyOwnRows()
    {
        var own = await CreateNotificationAsync();
        var other = new Notification
        {
            Id = Guid.NewGuid(),
            Title = "Someone else's notification",
            ActionLabel = "Open it",
            Source = TestSources.TeamUpdate.Name,
            CreatedAt = _clock.GetCurrentInstant(),
        };
        other.Recipients.Add(new NotificationRecipient { NotificationId = other.Id, UserId = Guid.NewGuid() });
        _dbContext.Notifications.Add(other);
        await _dbContext.SaveChangesAsync();

        var slices = await _service.ContributeForUserAsync(_userId, CancellationToken.None);

        var slice = slices.Should().ContainSingle().Subject;
        slice.SectionName.Should().Be(NotificationInboxService.Notifications);
        var json = System.Text.Json.JsonSerializer.Serialize(slice.Data);
        json.Should().Contain(own.Title).And.NotContain(other.Title).And.NotContain("ActionLabel");
    }

    [HumansTheory]
    [Xunit.InlineData(null)]
    [Xunit.InlineData("suspension")]
    public async Task ResolveBySourceAsync_RefreshesBadgesForEveryRecipient(string? sourceKey)
    {
        var otherUserId = Guid.NewGuid();
        var shared = await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Plain);
        shared.SourceKey = "suspension";
        var unrelated = await CreateNotificationAsync();
        foreach (var notification in new[] { shared, unrelated })
        {
            notification.Recipients.Add(new NotificationRecipient
            {
                NotificationId = notification.Id,
                UserId = otherUserId,
            });
        }
        await _dbContext.SaveChangesAsync();

        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((1, 1));
        (await _service.GetUnreadBadgeCountsAsync(otherUserId)).Should().Be((1, 1));

        await _service.ResolveBySourceAsync(_userId, TestSources.Plain, sourceKey: sourceKey);

        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 1));
        (await _service.GetUnreadBadgeCountsAsync(otherUserId)).Should().Be((0, 1));
    }

    [HumansFact]
    public async Task GetBadgeCounts_ReadRacesMarkAllRead_StaysFresh()
    {
        var snapshot = new TaskCompletionSource<(int Actionable, int Informational)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repo = Substitute.For<INotificationRepository>();
        repo.GetUnreadBadgeCountsAsync(_userId)
            .Returns(snapshot.Task, Task.FromResult((Actionable: 0, Informational: 0)));
        var service = new NotificationInboxService(repo, TestSources.Registry, _clock);

        var beforeWrite = service.GetUnreadBadgeCountsAsync(_userId);
        await service.MarkAllReadAsync(_userId);
        snapshot.SetResult((1, 0));
        (await beforeWrite).Should().Be((1, 0));

        (await service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 0));
    }

    [HumansFact]
    public async Task PurgeExpiredAsync_PurgedRows_UpdateRecipientBadges()
    {
        var otherUserId = Guid.NewGuid();
        var stale = await CreateNotificationAsync();
        _clock.Advance(Duration.FromDays(40));
        var retired = await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Retired);
        await CreateNotificationAsync(); // Fresh informational notification survives.
        foreach (var notification in new[] { stale, retired })
        {
            notification.Recipients.Add(new NotificationRecipient
            {
                NotificationId = notification.Id,
                UserId = otherUserId,
            });
        }
        await _dbContext.SaveChangesAsync();

        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((1, 2));
        (await _service.GetUnreadBadgeCountsAsync(otherUserId)).Should().Be((1, 1));

        (await _service.PurgeExpiredAsync()).Should().Be((0, 1, 1));

        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 1));
        (await _service.GetUnreadBadgeCountsAsync(otherUserId)).Should().Be((0, 0));
    }

    [HumansFact]
    public async Task PurgeExpiredAsync_ShowsCommittedDeletionAfterLaterFailure()
    {
        var repo = Substitute.For<INotificationRepository>();
        repo.DeleteUnresolvedInformationalOlderThanAsync(Arg.Any<Instant>())
            .Returns(1);
        repo.DeleteUnresolvedBySourcesAsync(Arg.Any<IReadOnlyList<string>>())
            .Returns<Task<int>>(_ =>
                throw new InvalidOperationException("Retention storage failed."));
        repo.GetUnreadBadgeCountsAsync(_userId).Returns((0, 1), (0, 0));
        var service = new NotificationInboxService(repo, TestSources.Registry, _clock);
        (await service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 1));

        await ((Func<Task>)(async () => await service.PurgeExpiredAsync()))
            .Should().ThrowAsync<InvalidOperationException>();

        (await service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 0));
    }

    [HumansFact]
    public async Task ResolveAsync_RejectsInformationalWithoutResolvingIt()
    {
        var notification = await CreateNotificationAsync();

        var result = await _service.ResolveAsync(notification.Id, _userId);

        result.Forbidden.Should().BeTrue();
        var stored = await _dbContext.Notifications.AsNoTracking()
            .SingleAsync(n => n.Id == notification.Id);
        stored.ResolvedAt.Should().BeNull();
        stored.ResolvedByUserId.Should().BeNull();
    }

    [HumansFact]
    public async Task ResolveAsync_ResolvesNotification()
    {
        var notification = await CreateNotificationAsync(NotificationClass.Actionable);

        var result = await _service.ResolveAsync(notification.Id, _userId);

        result.Should().Be(new NotificationMutationOutcome(NotFound: false, Forbidden: false));

        var updated = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == notification.Id);
        updated.ResolvedAt.Should().NotBeNull();
        updated.ResolvedByUserId.Should().Be(_userId);
    }

    [HumansFact]
    public async Task ResolveAsync_Unread_ClearsUnreadCount()
    {
        // Resolve leaves ReadAt alone: unread queries also filter ResolvedAt == null.
        var notification = await CreateNotificationAsync(NotificationClass.Actionable);

        await _service.ResolveAsync(notification.Id, _userId);

        var recipient = await _dbContext.NotificationRecipients.AsNoTracking()
            .SingleAsync(r => r.NotificationId == notification.Id && r.UserId == _userId);
        recipient.ReadAt.Should().BeNull();

        var counts = await _service.GetUnreadBadgeCountsAsync(_userId);
        counts.Actionable.Should().Be(0);
        counts.Informational.Should().Be(0);
    }

    [HumansFact]
    public async Task GetInboxAsync_ResolvedFilter_ReportsAllTab()
    {
        await CreateNotificationAsync(resolvedAt: _clock.GetCurrentInstant(), resolvedByUserId: _userId);

        var result = await _service.GetInboxAsync(
            _userId, search: null, filter: "resolved", tab: "unread");

        result.EffectiveTab.Should().Be("all");
        result.Resolved.Should().ContainSingle();
    }

    [HumansFact]
    public async Task GetInboxAsync_CarriesTheResolverId()
    {
        var resolverId = Guid.NewGuid();
        var notification = await CreateNotificationAsync(
            resolvedAt: _clock.GetCurrentInstant(), resolvedByUserId: resolverId);
        _dbContext.NotificationRecipients.Add(new NotificationRecipient
        {
            NotificationId = notification.Id,
            UserId = Guid.NewGuid(),
        });
        await _dbContext.SaveChangesAsync();
        var result = await _service.GetInboxAsync(
            _userId, search: null, filter: "resolved", tab: "all");

        result.Resolved.Should().ContainSingle().Which.ResolvedByUserId.Should().Be(resolverId);
    }

    [HumansFact]
    public async Task ResolveAsync_ReturnsNotFoundForMissingNotification()
    {
        var result = await _service.ResolveAsync(Guid.NewGuid(), _userId);

        result.NotFound.Should().BeTrue();
    }

    [HumansFact]
    public async Task ResolveAsync_ReturnsForbiddenIfNotRecipient()
    {
        var notification = await CreateNotificationAsync(NotificationClass.Actionable);

        var result = await _service.ResolveAsync(notification.Id, Guid.NewGuid());

        result.Forbidden.Should().BeTrue();
    }

    [HumansFact]
    public async Task ResolveAsync_IdempotentIfAlreadyResolved()
    {
        var now = _clock.GetCurrentInstant();
        var notification = await CreateNotificationAsync(
            NotificationClass.Actionable,
            resolvedAt: now,
            resolvedByUserId: _userId);

        var result = await _service.ResolveAsync(notification.Id, _userId);

        result.Should().Be(new NotificationMutationOutcome(NotFound: false, Forbidden: false));
    }

    [HumansFact]
    public async Task DismissAsync_DismissesInformationalNotification()
    {
        var notification = await CreateNotificationAsync();

        var result = await _service.DismissAsync(notification.Id, _userId);

        result.Should().Be(new NotificationMutationOutcome(NotFound: false, Forbidden: false));

        var updated = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == notification.Id);
        updated.ResolvedAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task DismissAsync_RejectsDismissOfActionableNotification()
    {
        var notification = await CreateNotificationAsync(NotificationClass.Actionable);

        var result = await _service.DismissAsync(notification.Id, _userId);

        result.Forbidden.Should().BeTrue();
    }

    [HumansFact]
    public async Task DismissAsync_ReturnsForbiddenIfNotRecipient()
    {
        var notification = await CreateNotificationAsync();

        var result = await _service.DismissAsync(notification.Id, Guid.NewGuid());

        result.Forbidden.Should().BeTrue();
        var unchanged = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == notification.Id);
        unchanged.ResolvedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task DismissAsync_ReturnsNotFoundForMissing()
    {
        var result = await _service.DismissAsync(Guid.NewGuid(), _userId);

        result.NotFound.Should().BeTrue();
    }

    [HumansFact]
    public async Task MarkReadAsync_SetsReadAt()
    {
        var notification = await CreateNotificationAsync();

        var result = await _service.MarkReadAsync(notification.Id, _userId);

        result.Should().Be(new NotificationMutationOutcome(NotFound: false, Forbidden: false));

        var recipient = await _dbContext.NotificationRecipients
            .AsNoTracking()
            .FirstAsync(nr => nr.NotificationId == notification.Id && nr.UserId == _userId);
        recipient.ReadAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task MarkReadAsync_ReturnsNotFoundIfNotRecipient()
    {
        var notification = await CreateNotificationAsync();

        var result = await _service.MarkReadAsync(notification.Id, Guid.NewGuid());

        result.NotFound.Should().BeTrue();
    }

    [HumansFact]
    public async Task MarkAllReadAsync_MarksAllUnreadAsRead()
    {
        await CreateNotificationAsync();
        await CreateNotificationAsync();

        await _service.MarkAllReadAsync(_userId);

        var unread = await _dbContext.NotificationRecipients
            .AsNoTracking()
            .Where(nr => nr.UserId == _userId && nr.ReadAt == null)
            .CountAsync();
        unread.Should().Be(0);
    }

    [HumansFact]
    public async Task BulkResolveAsync_ResolvesMultipleActionableNotifications()
    {
        var n1 = await CreateNotificationAsync(NotificationClass.Actionable);
        var n2 = await CreateNotificationAsync(NotificationClass.Actionable);

        await _service.BulkResolveAsync([n1.Id, n2.Id], _userId);

        var resolved = await _dbContext.Notifications
            .AsNoTracking()
            .Where(n => n.ResolvedAt != null)
            .CountAsync();
        resolved.Should().Be(2);
    }

    [HumansFact]
    public async Task BulkResolveAsync_SkipsInformationalNotifications()
    {
        var actionable = await CreateNotificationAsync(NotificationClass.Actionable);
        var informational = await CreateNotificationAsync();

        await _service.BulkResolveAsync([actionable.Id, informational.Id], _userId);

        var resolvedActionable = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == actionable.Id);
        resolvedActionable.ResolvedAt.Should().NotBeNull();

        var unresolvedInfo = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == informational.Id);
        unresolvedInfo.ResolvedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task BulkResolveAsync_LeavesOtherUsersNotificationsAlone()
    {
        var notification = await CreateNotificationAsync(NotificationClass.Actionable);

        await _service.BulkResolveAsync([notification.Id], Guid.NewGuid());

        var unchanged = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == notification.Id);
        unchanged.ResolvedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task BulkDismissAsync_DismissesMultipleInformationalNotifications()
    {
        var n1 = await CreateNotificationAsync();
        var n2 = await CreateNotificationAsync();

        await _service.BulkDismissAsync([n1.Id, n2.Id], _userId);

        var resolved = await _dbContext.Notifications
            .AsNoTracking()
            .Where(n => n.ResolvedAt != null)
            .CountAsync();
        resolved.Should().Be(2);
    }

    [HumansFact(Timeout = 10000)]
    public async Task BulkDismissAsync_SkipsActionableNotifications()
    {
        var actionable = await CreateNotificationAsync(NotificationClass.Actionable);
        var informational = await CreateNotificationAsync();

        await _service.BulkDismissAsync([actionable.Id, informational.Id], _userId);

        var unresolvedActionable = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == actionable.Id);
        unresolvedActionable.ResolvedAt.Should().BeNull();

        var resolvedInfo = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == informational.Id);
        resolvedInfo.ResolvedAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task BulkDismissAsync_LeavesOtherUsersNotificationsAlone()
    {
        var notification = await CreateNotificationAsync();

        await _service.BulkDismissAsync([notification.Id], Guid.NewGuid());

        var unchanged = await _dbContext.Notifications.AsNoTracking().FirstAsync(n => n.Id == notification.Id);
        unchanged.ResolvedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task ClickThroughAsync_Unread_MarksRead()
    {
        var notification = await CreateNotificationAsync();

        var url = await _service.ClickThroughAsync(notification.Id, _userId);

        url.Should().Be("/test");

        var recipient = await _dbContext.NotificationRecipients
            .AsNoTracking()
            .FirstAsync(nr => nr.NotificationId == notification.Id && nr.UserId == _userId);
        recipient.ReadAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task ClickThroughAsync_ReturnsNullIfNotRecipient()
    {
        var notification = await CreateNotificationAsync();

        var url = await _service.ClickThroughAsync(notification.Id, Guid.NewGuid());

        url.Should().BeNull();
    }

    [HumansFact]
    public async Task GetPopupAsync_ReturnsUnresolvedNotificationsSplitByClass()
    {
        await CreateNotificationAsync(NotificationClass.Actionable);
        await CreateNotificationAsync();
        await CreateNotificationAsync(
            NotificationClass.Actionable,
            resolvedAt: _clock.GetCurrentInstant(),
            resolvedByUserId: _userId); // resolved — should not appear

        var result = await _service.GetPopupAsync(_userId);

        result.Actionable.Should().HaveCount(1);
        result.Informational.Should().HaveCount(1);
        result.Actionable.Single().Body.Should().Be("Test body");
    }

    [HumansFact]
    public async Task GetPopupAsync_DropsAnItemOnceItsRecipientOpensIt()
    {
        var opened = await CreateNotificationAsync(NotificationClass.Actionable);

        await _service.ClickThroughAsync(opened.Id, _userId);

        var result = await _service.GetPopupAsync(_userId);
        result.Actionable.Should().BeEmpty();
        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 0));
    }

    [HumansFact]
    public async Task ResolveAsync_UpdatesBadgeCounts()
    {
        var notification = await CreateNotificationAsync(NotificationClass.Actionable);
        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((1, 0));

        await _service.ResolveAsync(notification.Id, _userId);

        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 0));
    }

    [HumansFact]
    public async Task MarkReadAsync_UpdatesBadgeCounts()
    {
        var notification = await CreateNotificationAsync();
        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 1));

        await _service.MarkReadAsync(notification.Id, _userId);

        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 0));
    }

    [HumansFact]
    public async Task MarkAllReadAsync_UpdatesBadgeCounts()
    {
        await CreateNotificationAsync();
        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 1));

        await _service.MarkAllReadAsync(_userId);

        (await _service.GetUnreadBadgeCountsAsync(_userId)).Should().Be((0, 0));
    }
}
