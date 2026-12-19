using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Users.Contracts;
using Humans.Web.Controllers;
using Humans.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;

namespace Humans.Web.Tests.Controllers;

public sealed class AccountControllerSignupTests
{
    private const string Token = "valid-signup-token";
    private const string Email = "signup@example.com";

    [HumansTheory]
    [Xunit.InlineData(0)]
    [Xunit.InlineData(1)]
    [Xunit.InlineData(2)]
    public async Task CompleteSignup_OverlongName_PreservesInputWithoutRedeemingToken(int field)
    {
        var signInLinks = SignupLinks();
        var provisioning = Substitute.For<IAccountProvisioningService>();
        var controller = Controller(SignIn(), signInLinks, provisioning);
        string[] names = ["Burner", "First", "Last"];
        names[field] = new string('x', 257);

        var result = await controller.CompleteSignup(Token, names[0], names[1], names[2], Email, "/Calendar");

        result.Should().BeOfType<ViewResult>().Which.ViewName.Should().Be("CompleteSignup");
        controller.ModelState.IsValid.Should().BeFalse();
        controller.ModelState[new[] { "burnerName", "firstName", "lastName" }[field]]!
            .Errors.Should().ContainSingle(error => string.Equals(error.ErrorMessage, "Validation_MaxLength", StringComparison.Ordinal));
        controller.ViewData["Token"].Should().Be(Token);
        controller.ViewData["Email"].Should().Be(Email);
        controller.ViewData["ReturnUrl"].Should().Be("/Calendar");
        controller.ViewData["BurnerName"].Should().Be(names[0]);
        controller.ViewData["FirstName"].Should().Be(names[1]);
        controller.ViewData["LastName"].Should().Be(names[2]);
        await signInLinks.DidNotReceive().ConsumeSignupTokenAsync(Arg.Any<string>(), Arg.Any<string?>());
        provisioning.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task CompleteSignup_BlankName_LeavesTokenUnspent()
    {
        var signInLinks = SignupLinks();
        var controller = Controller(SignIn(), signInLinks, Substitute.For<IAccountProvisioningService>());

        var result = await controller.CompleteSignup(Token, "Burner", " ", "Last", Email, "/");

        result.Should().BeOfType<ViewResult>().Which.ViewName.Should().Be("CompleteSignup");
        controller.ViewData["Token"].Should().Be(Token);
        await signInLinks.DidNotReceive().ConsumeSignupTokenAsync(Arg.Any<string>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CompleteSignup_ProvisioningThrows_ReleasesReservation()
    {
        var signIn = SignIn();
        var signInLinks = SignupLinks();
        var provisioning = Substitute.For<IAccountProvisioningService>();
        var failure = new InvalidOperationException();
        provisioning.CompleteSignInLinkSignupAsync(Email, "Burner", "First", "Last", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SignInLinkSignupResult>(failure));
        var controller = Controller(signIn, signInLinks, provisioning);

        var thrown = await Xunit.Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.CompleteSignup(Token, "Burner", "First", "Last", Email, "/"));

        thrown.Should().BeSameAs(failure);
        signInLinks.Received(1).ReleaseSignupToken(Token);
        await signIn.DidNotReceiveWithAnyArgs().SignInAsync(default);
    }

    [HumansFact]
    public async Task SignInLink_ValidToken_SignsInById()
    {
        var userId = Guid.NewGuid();
        var signIn = SignIn();
        var signInLinks = Substitute.For<ISignInLinkService>();
        signInLinks.VerifySignInTokenAsync(userId, "login-token", Arg.Any<CancellationToken>()).Returns((SignInLinkFailure?)null);
        var controller = Controller(signIn, signInLinks, Substitute.For<IAccountProvisioningService>());

        await controller.SignInLink(userId, "login-token", "/");

        await signIn.Received(1).SignInAsync(userId);
    }

    [HumansFact]
    public async Task SignInLink_InvalidToken_DoesNotSignIn()
    {
        var userId = Guid.NewGuid();
        var signIn = SignIn();
        var signInLinks = Substitute.For<ISignInLinkService>();
        signInLinks.VerifySignInTokenAsync(userId, "bad-token", Arg.Any<CancellationToken>()).Returns(SignInLinkFailure.Expired);
        var controller = Controller(signIn, signInLinks, Substitute.For<IAccountProvisioningService>());

        var result = await controller.SignInLink(userId, "bad-token", "/");

        var view = result.Should().BeOfType<ViewResult>().Which;
        view.ViewName.Should().Be("SignInLinkError");
        view.Model.Should().Be("expired");
        await signIn.DidNotReceiveWithAnyArgs().SignInAsync(default);
    }

    [HumansFact]
    public async Task CompleteSignup_Created_SignsInTheCreatedUser()
    {
        var userId = Guid.NewGuid();
        var signIn = SignIn();
        var signInLinks = SignupLinks();
        var provisioning = Substitute.For<IAccountProvisioningService>();
        provisioning.CompleteSignInLinkSignupAsync(Email, "Burner", "First", "Last", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new SignInLinkSignupResult(SignInLinkSignupOutcome.Created, userId));
        var controller = Controller(signIn, signInLinks, provisioning);

        await controller.CompleteSignup(Token, "Burner", "First", "Last", Email, "/");

        await signIn.Received(1).SignInAsync(userId);
        signInLinks.DidNotReceive().ReleaseSignupToken(Arg.Any<string>());
    }

    private static ISignInLinkService SignupLinks()
    {
        var links = Substitute.For<ISignInLinkService>();
        var verified = new SignInLinkSignupCheck(Email, null);
        links.VerifySignupToken(Token, Email).Returns(verified);
        links.ConsumeSignupTokenAsync(Token, Email).Returns(verified);
        return links;
    }

    private static IUserSignInService SignIn()
    {
        var signIn = Substitute.For<IUserSignInService>();
        signIn.SignInAsync(Arg.Any<Guid>()).Returns(true);
        return signIn;
    }

    private static AccountController Controller(
        IUserSignInService signIn, ISignInLinkService signInLinks, IAccountProvisioningService provisioning)
    {
        var localizer = Substitute.For<IStringLocalizer<Base.SharedResource>>();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        localizer[Arg.Any<string>(), Arg.Any<object[]>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = new AccountController(
            signIn, Substitute.For<IUserService>(), Substitute.For<IUserWrite>(),
            SystemClock.Instance, FixedOrgTimeZone.Madrid, NullLogger<AccountController>.Instance, Substitute.For<IExternalLoginService>(),
            signInLinks, provisioning, null!, new SignInMethodCounter(), localizer,
            Substitute.For<Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            Url = Substitute.For<IUrlHelper>(),
        };
        controller.Url.Content(Arg.Any<string>()).Returns(call => call.Arg<string>());
        return controller;
    }
}
