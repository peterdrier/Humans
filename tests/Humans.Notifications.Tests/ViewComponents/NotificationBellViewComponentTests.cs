using AwesomeAssertions;
using Humans.Notifications.Services;
using Humans.Notifications.Models;
using Humans.Notifications.ViewComponents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NSubstitute;

namespace Humans.Notifications.Tests.ViewComponents;

public sealed class NotificationBellViewComponentTests
{
    [HumansFact]
    public async Task Bell_IncompleteResult_ShowsUnavailable()
    {
        var inbox = Substitute.For<INotificationInboxService>();
        inbox.GetInboxAsync(default, true).Returns(new NotificationInboxResult([], [], [], true));
        var component = new NotificationBellViewComponent(inbox)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test")),
                    },
                },
            },
        };
        var result = (await component.InvokeAsync()).Should().BeOfType<ViewViewComponentResult>().Subject;
        result.ViewData!.Model.Should().Be(new NotificationBadgeViewModel(0, true));
    }
}
