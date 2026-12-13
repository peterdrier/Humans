using Humans.Users.Contracts;
using Humans.Email.Contracts;
using Humans.Notifications.Domain;
using Xunit;
using Humans.Notifications.Data;
using Humans.Notifications.Services;
using AwesomeAssertions;
using Humans.Notifications.Contracts;
using static Humans.Notifications.Tests.NotificationTestFixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;


namespace Humans.Notifications.Tests.Services;

public class NotificationEmitterTests : IDisposable
{
    private readonly PreferenceRegistry _dbContext = new();
    private readonly NotificationsDbContext _notificationsDb;
    private readonly FakeClock _clock;
    private readonly NotificationRepository _repo;
    private readonly ICommunicationPreferenceService _preferenceService = Substitute.For<ICommunicationPreferenceService>();
    private readonly NotificationEmitter _emitter;
    private readonly IUserService _users = StubUsers();

    public NotificationEmitterTests()
    {
        var notificationsOptions = TestDbOptions.InMemory<NotificationsDbContext>();

        _notificationsDb = new NotificationsDbContext(notificationsOptions);
        _clock = new FakeClock(Instant.FromUtc(2026, 4, 1, 12, 0));
        _repo = new NotificationRepository(new TestDbContextFactory<NotificationsDbContext>(notificationsOptions));

        _preferenceService.StubInboxDisabledFrom(_dbContext);

        _emitter = new NotificationEmitter(
            _repo, _preferenceService, _users, _clock,
            NullLogger<NotificationEmitter>.Instance);
    }

    public void Dispose()
    {
        _notificationsDb.Dispose();
        GC.SuppressFinalize(this);
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public async Task Send_UnavailableRecipients_SkipsThem(UserState? state)
    {
        var availableId = Guid.NewGuid();
        var unavailableId = Guid.NewGuid();
        var people = new Dictionary<Guid, UserInfo> { [availableId] = UserFixtures.MakeUserInfo(availableId) };
        if (state is not null)
            people[unavailableId] = UserFixtures.MakeUserInfo(unavailableId) with { State = state.Value };
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(people);

        await _emitter.SendAsync(TestSources.TeamUpdate, NotificationClass.Informational, NotificationPriority.Normal,
            "Update", [availableId, unavailableId]);

        var rows = await _notificationsDb.NotificationRecipients.AsNoTracking().ToListAsync();
        rows.Should().ContainSingle().Which.UserId.Should().Be(availableId);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_MergedRecipients_UsesSurvivorPreferences(bool suppressed)
    {
        var archivedId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var person = UserFixtures.MakeUserInfo(survivorId) with { MergedUserIds = [archivedId] };
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [archivedId] = person, [survivorId] = person });
        _dbContext.CommunicationPreferences.Add(new() { UserId = survivorId, Category = TestSources.TeamUpdate.Category, InboxEnabled = !suppressed });

        await _emitter.SendAsync(TestSources.TeamUpdate, NotificationClass.Informational, NotificationPriority.Normal,
            "Update", [archivedId, survivorId, archivedId]);

        var rows = await _notificationsDb.NotificationRecipients.AsNoTracking().ToListAsync();
        if (suppressed) rows.Should().BeEmpty();
        else rows.Should().ContainSingle().Which.UserId.Should().Be(survivorId);
        await _preferenceService.Received(1).GetUsersWithInboxDisabledAsync(
            Arg.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0] == survivorId),
            TestSources.TeamUpdate.Category);
    }

    [HumansFact]
    public async Task Send_AllMissingRecipients_WritesNothing()
    {
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());

        await _emitter.SendAsync(TestSources.TeamUpdate, NotificationClass.Informational, NotificationPriority.Normal,
            "Update", [Guid.NewGuid()]);

        (await _notificationsDb.Notifications.CountAsync()).Should().Be(0);
        _preferenceService.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Send_UserLookupFailure_WritesNothing()
    {
        var failure = new IOException("Users unavailable");
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromException<IReadOnlyDictionary<Guid, UserInfo>>(failure));

        var send = () => _emitter.SendAsync(TestSources.Plain, NotificationClass.Actionable, NotificationPriority.Normal,
            "Update", [Guid.NewGuid()], sourceKey: "key");

        (await send.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        (await _notificationsDb.Notifications.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task SendAsync_EmptyRecipientList_WritesNothing()
    {
        await _emitter.SendAsync(
            TestSources.TeamUpdate,
            NotificationClass.Informational,
            NotificationPriority.Normal,
            "Empty",
            recipientUserIds: []);

        (await _notificationsDb.Notifications.CountAsync()).Should().Be(0);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_CreatesOneNotificationPerRecipient_IndividualScope(bool duplicateRecipients)
    {
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();

        await _emitter.SendAsync(
            TestSources.TeamUpdate,
            NotificationClass.Informational,
            NotificationPriority.Normal,
            "Hello",
            recipientUserIds: duplicateRecipients ? [user1, user2, user1, user2] : [user1, user2]);

        var stored = await _notificationsDb.Notifications
            .AsNoTracking()
            .Include(n => n.Recipients)
            .OrderBy(n => n.Id)
            .ToListAsync();

        stored.Should().HaveCount(2);
        stored.Should().OnlyContain(n => n.Recipients.Count == 1);
        stored.SelectMany(n => n.Recipients).Select(r => r.UserId)
            .Should().BeEquivalentTo([user1, user2]);
    }

    [HumansFact]
    public async Task SendAsync_Informational_SuppressedRecipientsAreSkipped()
    {
        var suppressed = Guid.NewGuid();
        var allowed = Guid.NewGuid();

        _dbContext.CommunicationPreferences.Add(new()
        {
            UserId = suppressed,
            Category = TestSources.TeamUpdate.Category,
            InboxEnabled = false,
        });
        await _dbContext.SaveChangesAsync();

        await _emitter.SendAsync(
            TestSources.TeamUpdate,
            NotificationClass.Informational,
            NotificationPriority.Normal,
            "Filtered",
            recipientUserIds: [suppressed, allowed]);

        var rows = await _notificationsDb.NotificationRecipients.AsNoTracking().ToListAsync();
        rows.Should().ContainSingle();
        rows.Single().UserId.Should().Be(allowed);
    }

    [HumansFact]
    public async Task SendAsync_AllRecipientsSuppressed_WritesNothing()
    {
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();

        _dbContext.CommunicationPreferences.Add(new()
        {
            UserId = u1,
            Category = TestSources.TeamUpdate.Category,
            InboxEnabled = false,
        });
        _dbContext.CommunicationPreferences.Add(new()
        {
            UserId = u2,
            Category = TestSources.TeamUpdate.Category,
            InboxEnabled = false,
        });
        await _dbContext.SaveChangesAsync();

        await _emitter.SendAsync(
            TestSources.TeamUpdate,
            NotificationClass.Informational,
            NotificationPriority.Normal,
            "All suppressed",
            recipientUserIds: [u1, u2]);

        (await _notificationsDb.Notifications.CountAsync()).Should().Be(0);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Actionable_BypassesInboxSuppression(bool preferenceReadFails)
    {
        var suppressed = Guid.NewGuid();

        _dbContext.CommunicationPreferences.Add(new()
        {
            UserId = suppressed,
            Category = TestSources.Approval.Category,
            InboxEnabled = false,
        });
        await _dbContext.SaveChangesAsync();

        if (preferenceReadFails)
            _preferenceService.GetUsersWithInboxDisabledAsync(
                    Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<MessageCategory>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<IReadOnlySet<Guid>>(new InvalidOperationException("Preferences unavailable")));

        await _emitter.SendAsync(
            TestSources.Approval,
            NotificationClass.Actionable,
            NotificationPriority.High,
            "Action required",
            recipientUserIds: [suppressed], sourceKey: "approval");

        var rows = await _notificationsDb.NotificationRecipients.AsNoTracking().ToListAsync();
        rows.Should().ContainSingle(r => r.UserId == suppressed);
    }

    [HumansTheory]
    [InlineData(200, null)]
    [InlineData(201, null)]
    [InlineData(200, 2000)]
    [InlineData(201, 20)]
    [InlineData(40, 2001)]
    [InlineData(201, 2001)]
    public async Task SendAsync_LongCopy_FitsStorage(
        int titleLength, int? bodyLength)
    {
        var title = string.Concat(Enumerable.Repeat("🚀", titleLength));
        var body = bodyLength is { } length ? new string('Ω', length) : null;
        var entity = _notificationsDb.Model.FindEntityType(typeof(Notification))!;
        var titleLimit = entity.FindProperty(nameof(Notification.Title))!.GetMaxLength()!.Value;
        var bodyLimit = entity.FindProperty(nameof(Notification.Body))!.GetMaxLength()!.Value;

        await _emitter.SendAsync(TestSources.Plain, NotificationClass.Actionable,
            NotificationPriority.Normal, title, [Guid.NewGuid()], body, sourceKey: "one");

        var stored = await _notificationsDb.Notifications.AsNoTracking().SingleAsync();
        stored.Title.EnumerateRunes().Count().Should().BeLessThanOrEqualTo(titleLimit);
        if (stored.Body is not null)
            stored.Body.EnumerateRunes().Count().Should().BeLessThanOrEqualTo(bodyLimit);
        if (titleLength > titleLimit)
        {
            stored.Title.Should().Be(string.Concat(Enumerable.Repeat("🚀", titleLimit - 1)) + "…");
            stored.Body.Should().StartWith(title);
        }
        else
        {
            stored.Title.Should().Be(title);
            if (bodyLength is null || bodyLength <= bodyLimit) stored.Body.Should().Be(body);
        }
        if (bodyLength > bodyLimit) stored.Body.Should().EndWith("…");
    }

    [HumansFact]
    public async Task SendAsync_Persists_AllProvidedFields()
    {
        var user = Guid.NewGuid();

        await _emitter.SendAsync(
            TestSources.ShiftUpdate,
            NotificationClass.Actionable,
            NotificationPriority.Critical,
            "Title",
            recipientUserIds: [user],
            body: "Body text",
            actionUrl: "/somewhere",
            actionLabel: "Open",
            sourceKey: "coverage");

        var n = await _notificationsDb.Notifications.AsNoTracking().SingleAsync();
        n.Title.Should().Be("Title");
        n.Body.Should().Be("Body text");
        n.ActionUrl.Should().Be("/somewhere");
        n.ActionLabel.Should().Be("Open");
        n.Source.Should().Be(TestSources.ShiftUpdate.Name);
        n.Class.Should().Be(NotificationClass.Actionable);
        n.Priority.Should().Be(NotificationPriority.Critical);
        n.SourceKey.Should().Be("coverage");
        n.CreatedAt.Should().Be(_clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task SendAsync_UpdatesRecipientBadgeCounts()
    {
        var user = Guid.NewGuid();
        var inbox = Inbox(_repo, _clock, user);
        (await inbox.GetInboxAsync()).Unread.Should().BeEmpty();

        await _emitter.SendAsync(
            TestSources.TeamUpdate,
            NotificationClass.Informational,
            NotificationPriority.Normal,
            "Cache evict",
            recipientUserIds: [user]);

        (await inbox.GetInboxAsync()).Unread.Should().ContainSingle();
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData(" key")]
    public async Task Send_InvalidPromptKey_SkipsDelivery(string? key)
    {
        await _emitter.SendAsync(TestSources.Plain, NotificationClass.Actionable, NotificationPriority.Normal,
            "Prompt", [Guid.NewGuid()], sourceKey: key);
        (await _notificationsDb.Notifications.AnyAsync()).Should().BeFalse();
    }

    [HumansFact]
    public async Task Send_Retry_PreservesReadUntilNewOccurrence()
    {
        var user = Guid.NewGuid();
        var first = _clock.GetCurrentInstant();
        Task SendAsync(string title) => _emitter.SendAsync(TestSources.Plain, NotificationClass.Actionable,
            NotificationPriority.High, title, [user], sourceKey: "one");
        await SendAsync("First");
        var id = (await _notificationsDb.Notifications.AsNoTracking().SingleAsync()).Id;
        await _repo.MarkReadAsync(user, [id], first);
        _clock.Advance(Duration.FromDays(1));
        await SendAsync("Updated");
        var row = await _notificationsDb.NotificationRecipients.AsNoTracking().Include(r => r.Notification).SingleAsync();
        row.Notification.Title.Should().Be("Updated");
        row.Notification.CreatedAt.Should().Be(first);
        row.ReadAt.Should().Be(first);
        await new NotificationService(_repo, _clock).ResolveBySourceKeyAsync(TestSources.Plain, "one", user);
        await SendAsync("Reassigned");
        var open = await _notificationsDb.NotificationRecipients.AsNoTracking().SingleAsync(r => r.Notification.ResolvedAt == null);
        open.NotificationId.Should().NotBe(id);
        open.ReadAt.Should().BeNull();
    }
}
