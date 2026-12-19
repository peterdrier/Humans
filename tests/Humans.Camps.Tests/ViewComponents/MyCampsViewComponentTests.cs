using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Enums;
using Humans.Camps.ViewComponents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Camps.Tests.ViewComponents;

public sealed class MyCampsViewComponentTests
{
    [HumansTheory]
    [Xunit.InlineData(ProfileCardViewMode.Public)]
    [Xunit.InlineData(ProfileCardViewMode.Admin)]
    public async Task InvokeAsync_AnonymousViewer_RendersNothing(ProfileCardViewMode viewMode)
    {
        var camps = Substitute.For<ICampManagement>();
        var component = Build(camps, new DefaultHttpContext());

        var result = await component.InvokeAsync(Guid.NewGuid(), viewMode);

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        camps.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task InvokeAsync_PublicProfile_RendersVisibleAffiliation()
    {
        var camps = Substitute.For<ICampManagement>();
        var userId = Guid.NewGuid();
        var affiliation = new CampingInfo(null, null, []);
        camps.GetVisibleCampingAsync().Returns(new Dictionary<Guid, CampingInfo> { [userId] = affiliation });
        var component = Build(camps, SignedIn(Guid.NewGuid()));

        var result = await component.InvokeAsync(userId, ProfileCardViewMode.Public);

        var model = result.Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model
            .Should().BeOfType<MyCampsViewModel>().Subject;
        model.Affiliation.Should().BeSameAs(affiliation);
        model.Events.Should().BeEmpty();
        model.Plan.Should().BeNull();
    }

    [HumansFact]
    public async Task InvokeAsync_PublicProfile_HidesUnlistedAffiliation()
    {
        var camps = Substitute.For<ICampManagement>();
        camps.GetVisibleCampingAsync().Returns(new Dictionary<Guid, CampingInfo>());
        var component = Build(camps, SignedIn(Guid.NewGuid()));

        var result = await component.InvokeAsync(Guid.NewGuid(), ProfileCardViewMode.Public);

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
    }

    [HumansFact]
    public async Task InvokeAsync_SelfModeForAnotherHuman_RendersNothing()
    {
        var camps = Substitute.For<ICampManagement>();
        var component = Build(camps, SignedIn(Guid.NewGuid()));

        var result = await component.InvokeAsync(Guid.NewGuid(), ProfileCardViewMode.Self);

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        camps.ReceivedCalls().Should().BeEmpty();
    }

    private static HttpContext SignedIn(Guid userId) => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")),
    };

    private static MyCampsViewComponent Build(ICampManagement camps, HttpContext httpContext) =>
        new(camps, NullLogger<MyCampsViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = httpContext },
            },
        };
}
