using System.Security.Claims;
using AwesomeAssertions;
using Humans.Notifications.Contracts;
using Humans.Notifications.Mcp;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;

namespace Humans.Notifications.Tests.Mcp;

public sealed class NotificationsToolTests
{
    private readonly INotificationInboxRead _inbox = Substitute.For<INotificationInboxRead>();
    private readonly ClaimsPrincipal _user = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));

    [HumansFact]
    public async Task List_Limit_CountsEveryRowButReturnsNewest()
    {
        _inbox.GetUnreadInboxAsync(_user, Arg.Any<CancellationToken>()).Returns(new NotificationInboxSnapshot(
            [Row("Shifts", 1), Row("Shifts", 3), Row("Camps", 2)], []));

        var result = await new NotificationsTool(_inbox).ListAsync(Context(), limit: 1, ct: Xunit.TestContext.Current.CancellationToken);

        result.Unread.Should().Be(3);
        result.Sources.Should().Equal(new SourceCount("Shifts", 2), new SourceCount("Camps", 1));
        result.Items.Select(i => i.Date).Should().Equal("2026-12-03T00:00:00Z");
    }

    private RequestContext<CallToolRequestParams> Context() =>
        new(Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" }) { User = _user };

    private static UnreadNotificationDto Row(string source, int day) =>
        new(new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc), source, $"{source} {day}", null,
            NotificationPriority.Normal, NotificationClass.Informational, true);
}
