using Humans.Notifications.Contracts;
using Humans.Base.Constants;
using Humans.Notifications.Models;
using Humans.Notifications.Data;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Notifications.Controllers;
using Humans.Notifications.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Notifications.Tests.Controllers;

public sealed class NotificationsControllerTests
{
    public enum InboxAction { Index, Popup, Resolve, Dismiss, MarkRead, MarkAllRead, BulkResolve, BulkDismiss, ClickThrough }

    [HumansTheory]
    [Xunit.InlineData(true, true)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(false, false)]
    public async Task BulkActions_RejectMalformedSelectionsBeforeMutating(bool resolve, bool authenticated)
    {
        var userId = Guid.NewGuid();
        var inbox = Substitute.For<INotificationInboxService>();
        var meterProvider = new NotificationMeterProvider([], NullLogger<NotificationMeterProvider>.Instance);
        var context = new DefaultHttpContext();
        if (authenticated)
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], null));
        var controller = new NotificationsController(inbox, users, meterProvider, NullLogger<NotificationsController>.Instance)
        {
            ControllerContext = new() { HttpContext = context }
        };
        controller.ModelState.AddModelError("selectedIds[1]", "Invalid identifier");
        var selected = new List<Guid> { Guid.NewGuid(), Guid.Empty };

        var result = resolve
            ? await controller.BulkResolve(selected)
            : await controller.BulkDismiss(selected);

        if (authenticated)
            result.Should().BeOfType<BadRequestObjectResult>();
        else
            result.Should().BeOfType<UnauthorizedResult>();
        await inbox.DidNotReceive().BulkResolveAsync(Arg.Any<List<Guid>>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await inbox.DidNotReceive().BulkDismissAsync(Arg.Any<List<Guid>>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

}
