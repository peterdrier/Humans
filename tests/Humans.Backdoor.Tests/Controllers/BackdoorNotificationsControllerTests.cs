using NodaTime;
using Humans.Backdoor.Authentication;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Backdoor.Controllers;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace Humans.Backdoor.Tests.Controllers;

/// <summary>
/// The formatting the machine notifications API does on top of
/// <see cref="INotificationInboxRead"/>. Everything below is controller work: the service is
/// a substitute throughout.
/// </summary>
public class BackdoorNotificationsControllerTests
{
    private readonly INotificationInboxRead _inbox = Substitute.For<INotificationInboxRead>();
    private readonly BackdoorNotificationsController _sut;

    public BackdoorNotificationsControllerTests() =>
        _sut = new BackdoorNotificationsController(_inbox, Substitute.For<IUserService>());

    [HumansFact]
    public async Task Get_IncompleteInbox_ReturnsUnavailable()
    {
        _inbox.GetUnreadInboxAsync().Returns(new NotificationInboxSnapshot([], []) { Incomplete = true });
        (await _sut.Get()).Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(503);
    }

    [HumansFact]
    public async Task Get_KeyOwner_GetsRowsWithMeters()
    {
        var userId = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], BackdoorApiKeyHandler.SchemeName));
        _sut.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } };
        var createdAt = Instant.FromUtc(2026, 4, 10, 9, 0);
        _inbox.GetUnreadInboxAsync(Arg.Any<CancellationToken>()).Returns(new NotificationInboxSnapshot(
            [
                new UnreadNotificationDto(
                    createdAt - Duration.FromDays(1), "TeamUpdate", "Older notification",
                    null, NotificationPriority.Normal, NotificationClass.Informational, false),
                new UnreadNotificationDto(
                    createdAt, "ConsentReviewNeeded", "Consent review pending: Alice",
                    "/Consent/ReviewQueue", NotificationPriority.High, NotificationClass.Actionable, true),
            ],
            [
                new NotificationMeterDto("Lower priority", 2, "/Lower") { Priority = 1 },
                new NotificationMeterDto("Ticket sync error", 1, "/Tickets") { Priority = 4 },
            ]));

        var result = await _sut.Get();

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
        var notification = json.RootElement.GetProperty("notifications")[0];
        notification.GetProperty("date").GetDateTime().Should().Be(createdAt.ToDateTimeUtc());
        notification.GetProperty("source").GetString().Should().Be("ConsentReviewNeeded");
        notification.GetProperty("subject").GetString().Should().Be("Consent review pending: Alice");
        notification.GetProperty("link").GetString().Should().Be("/Consent/ReviewQueue");
        notification.GetProperty("priority").GetString().Should().Be("high");
        notification.GetProperty("class").GetString().Should().Be("actionable");
        notification.GetProperty("unread").GetBoolean().Should().BeTrue();
        json.RootElement.GetProperty("notifications").GetArrayLength().Should().Be(2);
        json.RootElement.GetProperty("notifications")[1].GetProperty("subject").GetString().Should().Be("Older notification");

        var meter = json.RootElement.GetProperty("meters")[0];
        meter.GetProperty("label").GetString().Should().Be("Ticket sync error");
        meter.GetProperty("count").GetInt32().Should().Be(1);
        meter.GetProperty("link").GetString().Should().Be("/Tickets");
        json.RootElement.GetProperty("meters").GetArrayLength().Should().Be(2);
        json.RootElement.GetProperty("meters")[1].GetProperty("label").GetString().Should().Be("Lower priority");
    }
}
