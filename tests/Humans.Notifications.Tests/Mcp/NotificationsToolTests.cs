using NodaTime;
using AwesomeAssertions;
using Humans.Notifications.Contracts;
using Humans.Notifications.Mcp;
using NSubstitute;

namespace Humans.Notifications.Tests.Mcp;

public sealed class NotificationsToolTests
{
    private readonly INotificationInboxRead _inbox = Substitute.For<INotificationInboxRead>();

    [HumansFact]
    public async Task List_Limit_CountsEveryRowButReturnsNewest()
    {
        _inbox.GetUnreadInboxAsync(Arg.Any<CancellationToken>()).Returns(new NotificationInboxSnapshot(
            [Row("Shifts", 1), Row("Shifts", 3), Row("Camps", 2)], []));

        var result = await new NotificationsTool(_inbox).ListAsync(limit: 1);

        result.Unread.Should().Be(3);
        result.Sources.Should().Equal(new SourceCount("Shifts", 2), new SourceCount("Camps", 1));
        result.Items.Select(i => i.Date).Should().Equal("2026-12-03T00:00:00Z");
    }

    [HumansFact]
    public async Task List_IncompleteInbox_RequestsRetry()
    {
        _inbox.GetUnreadInboxAsync().Returns(new NotificationInboxSnapshot([], []) { Incomplete = true });
        var read = () => new NotificationsTool(_inbox).ListAsync();
        (await read.Should().ThrowAsync<ModelContextProtocol.McpException>()).WithMessage("Inbox incomplete. Try again.");
    }

    private static UnreadNotificationDto Row(string source, int day) =>
        new(Instant.FromUtc(2026, 12, day, 0, 0), source, $"{source} {day}", null,
            NotificationPriority.Normal, NotificationClass.Informational, true);
}
