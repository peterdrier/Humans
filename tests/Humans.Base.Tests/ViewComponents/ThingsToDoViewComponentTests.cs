using Humans.Base.Models;
using AwesomeAssertions;
using Humans.Base.ViewComponents;
using Humans.Base.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NSubstitute;

namespace Humans.Base.Tests.ViewComponents;

public class ThingsToDoViewComponentTests
{
    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ThingsToDo_ContributorFails_PreservesHealthyEntries(bool deferred)
    {
        var contributor = Substitute.For<ISectionThingsToDo>();
        Exception failure = new IOException("Contributor unavailable");
        contributor.EntriesAsync(Arg.Any<IServiceProvider>(), Arg.Any<ClaimsPrincipal>(), Arg.Any<CancellationToken>())
            .Returns(deferred
                ? ValueTask.FromResult(PartialEntries(failure))
                : ValueTask.FromException<IEnumerable<ThingsToDoEntry>>(failure));
        var healthy = Substitute.For<ISectionThingsToDo>();
        healthy.EntriesAsync(Arg.Any<IServiceProvider>(), Arg.Any<ClaimsPrincipal>(), Arg.Any<CancellationToken>())
            .Returns(new[] { new ThingsToDoEntry("pending", "Pending", "icon", RawHref: "/") });
        var component = new ThingsToDoViewComponent([contributor, healthy], Substitute.For<IServiceProvider>(),
            NullLogger<ThingsToDoViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext { RequestAborted = Xunit.TestContext.Current.CancellationToken } },
            },
        };
        var load = () => component.InvokeAsync();

        var model = (await load()).Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model
            .Should().BeOfType<ThingsToDoViewModel>().Which;
        model.Items.Should().ContainSingle().Which.Title.Should().Be("Pending");
        await contributor.Received(1).EntriesAsync(Arg.Any<IServiceProvider>(), Arg.Any<ClaimsPrincipal>(),
            Xunit.TestContext.Current.CancellationToken);
    }

    private static IEnumerable<ThingsToDoEntry> PartialEntries(Exception failure)
    {
        yield return new ThingsToDoEntry("partial", "Partial", "icon", RawHref: "/");
        throw failure;
    }

    [HumansFact]
    public async Task ThingsToDo_IsolatesCancellationNotCausedByTheRequest()
    {
        var contributor = Substitute.For<ISectionThingsToDo>();
        contributor.EntriesAsync(Arg.Any<IServiceProvider>(), Arg.Any<ClaimsPrincipal>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException<IEnumerable<ThingsToDoEntry>>(new TaskCanceledException("Timed out")));
        var healthy = Substitute.For<ISectionThingsToDo>();
        healthy.EntriesAsync(Arg.Any<IServiceProvider>(), Arg.Any<ClaimsPrincipal>(), Arg.Any<CancellationToken>())
            .Returns(new[] { new ThingsToDoEntry("pending", "Pending", "icon", RawHref: "/") });
        var component = new ThingsToDoViewComponent([contributor, healthy], Substitute.For<IServiceProvider>(),
            NullLogger<ThingsToDoViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext() },
            },
        };

        (await component.InvokeAsync()).Should().BeOfType<ViewViewComponentResult>();
    }

}
