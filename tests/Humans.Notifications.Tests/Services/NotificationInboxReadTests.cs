using AwesomeAssertions;
using Humans.Notifications.Contracts;
using Humans.Notifications.Services;
using NodaTime;
using NSubstitute;

namespace Humans.Notifications.Tests.Services;

public sealed class NotificationInboxReadTests
{
    [HumansFact]
    public async Task Read_UnreadOnly_SeparatesWorkFromPersonalRows()
    {
        var inbox = Substitute.For<INotificationInboxService>();
        var row = new NotificationRowDto(Guid.NewGuid(), "New", null, "/item", NotificationPriority.High,
            TestSources.Approval.Name, NotificationClass.Actionable, Instant.FromUtc(2026, 4, 9, 9, 0), false);
        var work = new NotificationMeter
        {
            Title = "Applications",
            Count = 7,
            ActionUrl = "/queue",
            Audience = "Admins",
            Priority = 4,
        };
        inbox.GetInboxAsync().Returns(new NotificationInboxResult([row], [row with { Title = "Read" }], [work], false));
        var result = await new NotificationInboxRead(inbox).GetUnreadInboxAsync();
        result.Notifications.Should().ContainSingle().Which.Title.Should().Be("New");
        result.Meters.Should().ContainSingle().Which.Count.Should().Be(7);
        await inbox.DidNotReceiveWithAnyArgs().MarkReadAsync(default!);
    }
}
