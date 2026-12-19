using AwesomeAssertions;
using Humans.Calendar.Contracts;
using Humans.Calendar.Services;
using Humans.Calendar.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NodaTime;

namespace Humans.Calendar.Tests.Contracts;

public sealed class UserCalendarViewComponentTests
{
    [HumansFact]
    public async Task InvokeAsync_OrdersCommitmentsByStart()
    {
        var userId = Guid.NewGuid();
        var early = Instant.FromUtc(2026, 7, 1, 10, 0);
        var late = early.Plus(Duration.FromDays(1));
        var feed = Substitute.For<IICalFeedService>();
        feed.GetFeedItemsAsync(userId, Arg.Any<CancellationToken>()).Returns(new List<CalendarFeedItem>
        {
            new("late", "Events", "Late", null, late, late.Plus(Duration.FromHours(1)), null, null),
            new("early", "Shifts", "Early", null, early, early.Plus(Duration.FromHours(1)), null, null),
        });
        var tokens = Substitute.For<ICalendarFeedTokenService>();
        tokens.GetAsync(userId, Arg.Any<CancellationToken>()).Returns(Guid.NewGuid());
        var component = new UserCalendarViewComponent(feed, Substitute.For<IUserService>(), tokens,
            NullLogger<UserCalendarViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = new DefaultHttpContext(),
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()),
                },
            },
        };

        var result = await component.InvokeAsync(userId);
        var model = result.Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model
            .Should().BeOfType<UserCalendarViewModel>().Subject;

        model.Items.Select(i => i.Uid).Should().Equal("early", "late");
        model.HasFeedToken.Should().BeTrue();
    }

}
