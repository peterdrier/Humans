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
    private readonly NotificationRepository _repo;
    private readonly INotificationMeterContributor _owner = Substitute.For<INotificationMeterContributor>();
    private readonly Guid _userId = Guid.NewGuid();

    public NotificationInboxServiceTests()
    {
        var options = TestDbOptions.InMemory<NotificationsDbContext>();

        _dbContext = new NotificationsDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 4, 1, 12, 0));
        _repo = new NotificationRepository(new TestDbContextFactory<NotificationsDbContext>(options));

        _owner.GetMetersAsync(_userId, Arg.Any<CancellationToken>()).Returns([]);
        _service = NotificationTestFixtures.Inbox(_repo, _clock, _userId, _owner);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<Notification> CreateNotificationAsync(
        NotificationClass cls = NotificationClass.Informational,
        NotificationSourceDefinition? source = null,
        string? key = null)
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
            SourceKey = key,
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

    private void OfferWork()
    {
        _owner.GetMetersAsync(_userId, Arg.Any<CancellationToken>()).Returns([new NotificationMeter
        {
            Count = 1, Title = "Sign", Priority = 1, Audience = "you", ActionUrl = "/live",
            PromptKeys = [(TestSources.Approval.Name, "one")],
        }]);
    }

    [HumansFact]
    public async Task Read_RetiredCopy_IsRedactedBeforeCleanup()
    {
        var old = await CreateNotificationAsync(source: TestSources.Retired);
        (await _service.GetInboxAsync()).Unread.Should().BeEmpty();
        (await _service.ClickThroughAsync(old.Id)).Should().BeNull();
        var slices = await _service.ContributeForUserAsync(_userId, CancellationToken.None);
        var json = System.Text.Json.JsonSerializer.Serialize(slices.Single().Data);
        json.Should().Contain(old.Source).And.NotContain(old.Title).And.NotContain(old.Body!).And.NotContain(old.ActionUrl!);
    }

    [HumansFact]
    public async Task Read_MissingKeyOrEndedWork_HidesPrompt()
    {
        OfferWork();
        var ended = await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Approval, "other");
        await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Approval);
        (await _service.GetInboxAsync()).Unread.Should().BeEmpty();
        (await _service.ClickThroughAsync(ended.Id)).Should().BeNull();
        await _service.MarkReadAsync([ended.Id]);
        (await _dbContext.NotificationRecipients.AsNoTracking().ToListAsync()).Should().OnlyContain(r => r.ReadAt == null);
    }

    [HumansFact]
    public async Task Open_Prompt_LeavesWorkAfterAcknowledgement()
    {
        OfferWork();
        var prompt = await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Approval, "one");
        (await _service.GetInboxAsync(badgeOnly: true)).Unread.Should().ContainSingle();
        (await _service.ClickThroughAsync(prompt.Id)).Should().Be("/live");
        var result = await _service.GetInboxAsync();
        result.Unread.Should().BeEmpty();
        result.History.Should().BeEmpty();
        result.Meters.Should().ContainSingle();
        await _owner.Received(1).GetMetersAsync(_userId, Arg.Any<CancellationToken>());
        var next = NotificationTestFixtures.Inbox(_repo, _clock, _userId, _owner);
        (await next.GetInboxAsync()).Unread.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Acknowledge_MixedRecipients_RejectsWholeSelection()
    {
        var own = await CreateNotificationAsync();
        var foreign = await CreateNotificationAsync();
        var other = Guid.NewGuid();
        await _repo.ReassignRecipientsToUserAsync(_userId, other);
        var visible = await CreateNotificationAsync();
        (await _service.MarkReadAsync([visible.Id, foreign.Id])).Should().BeFalse();
        (await _service.ClickThroughAsync(own.Id)).Should().BeNull();
        (await _service.GetInboxAsync()).Unread.Should().ContainSingle().Which.Id.Should().Be(visible.Id);
    }

    [HumansFact]
    public async Task MarkRead_OlderSelection_PreservesLaterArrivals()
    {
        var shown = await CreateNotificationAsync();
        var later = await CreateNotificationAsync();
        (await _service.MarkReadAsync([shown.Id])).Should().BeTrue();
        (await _service.MarkReadAsync([shown.Id])).Should().BeTrue();
        var result = await _service.GetInboxAsync();
        result.Unread.Should().ContainSingle().Which.Id.Should().Be(later.Id);
        result.History.Should().ContainSingle().Which.Id.Should().Be(shown.Id);
    }

    [HumansFact]
    public async Task MarkRead_TwoRecipients_LeavesOtherUnread()
    {
        var row = await CreateNotificationAsync();
        var other = Guid.NewGuid();
        row.Recipients.Add(new NotificationRecipient { UserId = other, NotificationId = row.Id });
        await _dbContext.SaveChangesAsync();
        await _service.MarkReadAsync([row.Id]);
        var theirs = NotificationTestFixtures.Inbox(_repo, _clock, other);
        (await theirs.GetInboxAsync()).Unread.Should().ContainSingle().Which.Id.Should().Be(row.Id);
    }

    [HumansFact]
    public async Task Read_DuplicatePrompt_PreservesEitherReceipt()
    {
        OfferWork();
        await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Approval, "one");
        var copy = await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Approval, "one");
        (await _service.GetInboxAsync()).Unread.Should().ContainSingle();
        await _repo.MarkReadAsync(_userId, [copy.Id], _clock.GetCurrentInstant());
        (await _service.GetInboxAsync()).Unread.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Read_ExpiredDelivery_LeavesLiveWork()
    {
        OfferWork();
        var old = await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Approval, "one");
        _clock.Advance(Duration.FromDays(31));
        var result = await _service.GetInboxAsync();
        result.Unread.Should().BeEmpty();
        result.Meters.Should().ContainSingle();
        (await _service.ClickThroughAsync(old.Id)).Should().BeNull();
    }

    [HumansFact]
    public async Task Read_UnavailableOwner_NeverReportsClear()
    {
        _owner.GetMetersAsync(_userId, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<NotificationMeter>>(new IOException("unavailable")));
        var prompt = await CreateNotificationAsync(NotificationClass.Actionable, TestSources.Approval, "one");
        (await _service.GetInboxAsync(badgeOnly: true)).Incomplete.Should().BeTrue();
        (await _service.ClickThroughAsync(prompt.Id)).Should().BeNull();
        (await new NotificationInboxRead(_service).GetUnreadInboxAsync()).Incomplete.Should().BeTrue();
        OfferWork();
        var retry = NotificationTestFixtures.Inbox(_repo, _clock, _userId, _owner);
        (await retry.GetInboxAsync()).Unread.Should().ContainSingle();
    }

    [HumansFact]
    public async Task Badge_OnlyOutcomes_SkipsOwners()
    {
        await CreateNotificationAsync();
        (await _service.GetInboxAsync(badgeOnly: true)).Unread.Should().ContainSingle();
        await _owner.DidNotReceiveWithAnyArgs().GetMetersAsync(default, default);
    }

    [HumansTheory]
    [Xunit.InlineData("//elsewhere")]
    [Xunit.InlineData("https://elsewhere")]
    [Xunit.InlineData(null)]
    public async Task Follow_NoLocalLink_LeavesAlertUnread(string? url)
    {
        var row = await CreateNotificationAsync();
        row.ActionUrl = url;
        await _dbContext.SaveChangesAsync();
        (await _service.ClickThroughAsync(row.Id)).Should().BeNull();
        (await _service.GetInboxAsync()).Unread.Should().ContainSingle().Which.ActionUrl.Should().BeNull();
        (await _service.MarkReadAsync([row.Id])).Should().BeTrue();
        (await _service.GetInboxAsync()).Unread.Should().BeEmpty();
    }
}
