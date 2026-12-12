using System.Security.Claims;
using AwesomeAssertions;
using Humans.Notifications.Controllers;
using Humans.Notifications.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace Humans.Notifications.Tests.Controllers;

public sealed class NotificationsControllerTests
{
    private readonly INotificationInboxService _inbox = Substitute.For<INotificationInboxService>();

    private NotificationsController Controller(bool authenticated = true)
    {
        var context = new DefaultHttpContext();
        if (authenticated)
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        return new NotificationsController(_inbox, NotificationTestFixtures.StubUsers())
        {
            ControllerContext = new() { HttpContext = context }
        };
    }

    [HumansFact]
    public async Task MarkAllRead_MalformedSelection_RejectsBeforeWriting()
    {
        var controller = Controller();
        controller.ModelState.AddModelError("selectedIds[1]", "Invalid identifier");
        (await controller.MarkAllRead([Guid.NewGuid()])).Should().BeOfType<BadRequestObjectResult>();
        _inbox.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task MarkAllRead_MissingSelection_RejectsBeforeWriting()
    {
        (await Controller().MarkAllRead([])).Should().BeOfType<BadRequestObjectResult>();
        _inbox.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task MarkRead_Anonymous_RejectsBeforeWriting()
    {
        (await Controller(false).MarkRead(Guid.NewGuid())).Should().BeOfType<UnauthorizedResult>();
        _inbox.ReceivedCalls().Should().BeEmpty();
    }
}
