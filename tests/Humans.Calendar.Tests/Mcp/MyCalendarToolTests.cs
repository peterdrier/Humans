using System.Security.Claims;
using AwesomeAssertions;
using Humans.Calendar.Contracts;
using Humans.Calendar.Mcp;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Calendar.Tests.Mcp;

public sealed class MyCalendarToolTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 1, 12, 0);
    private readonly Guid _userId = Guid.NewGuid();
    private readonly IICalFeedService _feed = Substitute.For<IICalFeedService>();

    [HumansFact]
    public async Task List_FourteenDays_KeepsUpcomingOrRepeating()
    {
        _feed.GetFeedItemsAsync(_userId, Arg.Any<CancellationToken>()).Returns(
        [
            Item("past", -3), Item("soon", 2), Item("later", 30),
            Item("weekly", -60) with { RecurrenceRule = "FREQ=WEEKLY", RecurrenceTimezone = "Europe/Madrid" },
        ]);

        var result = await new MyCalendarTool(_feed, new FakeClock(Now))
            .ListAsync(Context(), days: 14, ct: Xunit.TestContext.Current.CancellationToken);

        result.Select(i => i.Title).Should().Equal("weekly", "soon");
    }

    private RequestContext<CallToolRequestParams> Context() =>
        new(Substitute.For<McpServer>(), new JsonRpcRequest { Method = RequestMethods.ToolsCall }, new CallToolRequestParams { Name = "test" })
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "test")),
        };

    private static CalendarFeedItem Item(string title, int days) =>
        new(title, "Shifts", title, null, Now + Duration.FromDays(days), Now + Duration.FromDays(days) + Duration.FromHours(2), null, null);
}
