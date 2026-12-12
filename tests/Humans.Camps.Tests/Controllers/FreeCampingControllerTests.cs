using System.Security.Claims;
using AwesomeAssertions;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NSubstitute;

namespace Humans.Camps.Tests.Controllers;

public sealed class FreeCampingControllerTests
{
    [HumansFact]
    public async Task Index_AnonymousViewer_RendersResourcesWithoutDirectory()
    {
        var camps = Substitute.For<ICampManagement>();
        var users = Substitute.For<IUserService>();
        var active = new FreeCampingResources(Guid.NewGuid(), "Active event", true, null, null, null);
        var past = new FreeCampingResources(Guid.NewGuid(), "Past event", false, "https://example.com", null, null);
        camps.GetFreeCampingAsync().Returns(new[] { past, active });
        var controller = Build(camps, users, new ClaimsPrincipal());

        var result = await controller.Index();

        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<FreeCampingViewModel>().Subject;
        model.Resources.Should().Be(active);
        model.Campers.Should().BeNull();
        model.CanDeclare.Should().BeFalse();
        await camps.DidNotReceive().GetVisibleCampingAsync(Arg.Any<Guid?>());
    }

    [HumansFact]
    public async Task Index_SignedInViewer_ListsOnlyOtherVisibleFreeCampers()
    {
        var camps = Substitute.For<ICampManagement>();
        var users = Substitute.For<IUserService>();
        var active = new FreeCampingResources(Guid.NewGuid(), "Active event", true, null, null, null);
        var viewer = Guid.NewGuid();
        var free = Guid.NewGuid();
        var named = Guid.NewGuid();
        camps.GetFreeCampingAsync().Returns(new[] { active });
        camps.GetVisibleCampingAsync(active.EventSettingsId).Returns(new Dictionary<Guid, CampingInfo>
        {
            [viewer] = new(null, null, []),
            [free] = new(null, null, []),
            [named] = new(Guid.NewGuid(), "Named camp", [])
        });
        users.GetUserInfosAsync(Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { free })))
            .Returns(new Dictionary<Guid, UserInfo>
            {
                [free] = UserInfo.Create(new User { Id = free, BurnerName = "Free camper", Email = "free@example.com" },
                    [], [], null)
            });
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, viewer.ToString())], "test");
        var controller = Build(camps, users, new ClaimsPrincipal(identity));

        var result = await controller.Index();

        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<FreeCampingViewModel>().Subject;
        model.Campers.Should().Equal(free);
    }

    private static FreeCampingController Build(ICampManagement camps, IUserService users, ClaimsPrincipal viewer) =>
        new(camps, users, Substitute.For<IStringLocalizer<CampsResource>>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = viewer } }
        };
}
