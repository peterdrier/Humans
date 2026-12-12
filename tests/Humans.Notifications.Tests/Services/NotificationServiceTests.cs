using Humans.Users.Contracts;
using Humans.Email.Contracts;
using Humans.Notifications.Data;
using Humans.Notifications.Services;
using AwesomeAssertions;
using static Humans.Notifications.Tests.NotificationTestFixtures;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;



namespace Humans.Notifications.Tests.Services;

public class NotificationServiceTests : IDisposable
{
    private readonly PreferenceRegistry _dbContext = new();
    private readonly NotificationsDbContext _notificationsDb;
    private readonly FakeClock _clock;
    private readonly NotificationRepository _repo;
    private readonly NotificationService _service;
    private readonly NotificationEmitter _emitter;
    private readonly IUserService _users = StubUsers();
    private readonly ICommunicationPreferenceService _preferenceService = Substitute.For<ICommunicationPreferenceService>();

    public NotificationServiceTests()
    {
        var notificationsOptions = TestDbOptions.InMemory<NotificationsDbContext>();

        _notificationsDb = new NotificationsDbContext(notificationsOptions);
        _clock = new FakeClock(Instant.FromUtc(2026, 4, 1, 12, 0));
        _repo = new NotificationRepository(new TestDbContextFactory<NotificationsDbContext>(notificationsOptions));

        _preferenceService.StubInboxDisabledFrom(_dbContext);

        _emitter = new NotificationEmitter(
            _repo, _preferenceService, _users, _clock,
            NullLogger<NotificationEmitter>.Instance);
        _service = new NotificationService(_repo, _clock);
    }

    public void Dispose()
    {
        _notificationsDb.Dispose();
        GC.SuppressFinalize(this);
    }

    [HumansFact]
    public async Task ReassignAsync_RefreshesBothUsersBadgeCountsAfterMovingRecipients()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        await _emitter.SendAsync(TestSources.TeamUpdate, NotificationClass.Informational,
            NotificationPriority.Normal, "Source notice", [source]);
        await _emitter.SendAsync(TestSources.TeamUpdate, NotificationClass.Informational,
            NotificationPriority.Normal, "Target notice", [target]);
        var from = Inbox(_repo, _clock, source);
        var to = Inbox(_repo, _clock, target);
        (await from.GetInboxAsync()).Unread.Count.Should().Be(1);
        (await to.GetInboxAsync()).Unread.Count.Should().Be(1);

        await _service.ReassignAsync(source, target, Guid.NewGuid(), _clock.GetCurrentInstant(), CancellationToken.None);

        (await from.GetInboxAsync()).Unread.Count.Should().Be(0);
        (await to.GetInboxAsync()).Unread.Count.Should().Be(2);
    }

    [HumansFact]
    public async Task ReassignAsync_PropagatesPersistenceFailure()
    {
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var failure = new IOException("Save acknowledgement lost");
        var repo = Substitute.For<INotificationRepository>();
        repo.ReassignRecipientsToUserAsync(source, target, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(failure));
        var service = new NotificationService(repo, _clock);

        var act = () => service.ReassignAsync(source, target, Guid.NewGuid(), _clock.GetCurrentInstant(), CancellationToken.None);

        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
    }
}
