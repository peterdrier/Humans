using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Email.Controllers;
using Humans.Email.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Humans.Email.Tests;

/// <summary>
/// Pause/resume post from the /Settings#email tab, so both
/// actions send the admin back there rather than to the /Email/EmailOutbox dashboard.
/// </summary>
public sealed class EmailControllerPauseSettingsRedirectTests
{
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IEmailOutboxManagement _outbox = Substitute.For<IEmailOutboxManagement>();

    public EmailControllerPauseSettingsRedirectTests()
    {
        _users.GetUserInfoAsync(_actorId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = _actorId }, [], [], profile: null));
    }

    private EmailController BuildSut()
    {
        var controller = new EmailController(
            _users, _outbox, NullLogger<EmailController>.Instance, Options.Create(new EmailSettings()));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, _actorId.ToString())], "test")),
        };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        return controller;
    }

    public enum EmailOperation
    {
        BackfillDailyCounts,
        PauseSending,
        ResumeSending,
        RetryOutboxMessage,
        DiscardOutboxMessage,
    }

    [HumansFact]
    public async Task PauseEmailSending_RedirectsToTheSettingsPageEmailTab()
    {
        var result = await BuildSut().PauseEmailSending();

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#email");
    }

    [HumansFact]
    public async Task ResumeEmailSending_RedirectsToTheSettingsPageEmailTab()
    {
        var result = await BuildSut().ResumeEmailSending();

        result.Should().BeOfType<RedirectResult>().Which.Url.Should().Be("/Settings#email");
    }
}
