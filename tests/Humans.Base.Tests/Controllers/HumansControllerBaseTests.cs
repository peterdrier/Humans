using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Base.Controllers;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;

namespace Humans.Base.Tests.Controllers;

public sealed class HumansControllerBaseTests
{
    [HumansFact]
    public void SetError_NoServiceProvider_SetsToast()
    {
        var controller = new TestController(Substitute.For<IUserService>());
        var http = new DefaultHttpContext();
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());

        controller.Error("Failed.");

        controller.TempData[TempDataKeys.ErrorMessage].Should().Be("Failed.");
    }

    [HumansFact]
    public void CurrentUserId_SignedIn_ReturnsClaimId()
    {
        var id = Guid.NewGuid();

        Controller(new Claim(ClaimTypes.NameIdentifier, id.ToString())).Id.Should().Be(id);
    }

    [HumansFact]
    public void CurrentUserId_NoIdClaim_Throws()
    {
        var controller = Controller();

        var read = () => controller.Id;

        read.Should().Throw<InvalidOperationException>().WithMessage("*No signed-in user id*");
    }

    private static TestController Controller(params Claim[] claims) =>
        new(Substitute.For<IUserService>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
            },
        };

    private sealed class TestController(IUserService users) : HumansControllerBase(users)
    {
        public Guid Id => CurrentUserId;

        public void Error(string message) => SetError(message);
    }
}
