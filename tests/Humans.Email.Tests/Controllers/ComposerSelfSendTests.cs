using System.Security.Claims;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Email.Controllers;
using Humans.Email.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Humans.Email.Tests.Controllers;

/// <summary>
/// The shared composer's "Send to me": one branded System email to the
/// signed-in human's own address, audited, never to anyone else; refused when signed out.
/// </summary>
public sealed class ComposerSelfSendTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IEmailService _email = Substitute.For<IEmailService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly ILogger<ComposerSelfSendService> _logger = Substitute.For<ILogger<ComposerSelfSendService>>();

    private ComposerSelfSendService BuildService()
    {
        var localizer = Substitute.For<IStringLocalizer<EmailResource>>().AddFormatting();
        localizer["Email_ComposerSelfTest_Subject"].Returns(new LocalizedString("s", "[Test] {0}"));
        localizer["Email_ComposerSelfTest_DefaultSubject"].Returns(new LocalizedString("d", "[Test] Preview"));
        return new ComposerSelfSendService(
            _users, _email, _audit, localizer,
            _logger);
    }

    private EmailPreviewController BuildController(bool signedIn)
    {
        var controller = new EmailPreviewController(
            Substitute.For<IUserService>(), Substitute.For<IEmailPreviewManagement>(), BuildService());
        var claims = signedIn ? new[] { new Claim(ClaimTypes.NameIdentifier, UserId.ToString()) } : [];
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
        };
        return controller;
    }

    private void GivenAddress(string? address, Guid? resolvedId = null) =>
        _users.GetUserInfoAsync(UserId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = resolvedId ?? UserId, Email = address }, [], [], null));

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task SendMarkdownToSelf_SignedIn_QueuesOneEmail(bool mergedAlias)
    {
        var resolvedId = mergedAlias ? Guid.NewGuid() : UserId;
        GivenAddress("me@example.com", resolvedId);

        var result = await BuildController(signedIn: true)
            .SendMarkdownToSelf("Hello", "**Hi** there");

        result.Should().BeOfType<JsonResult>();
        await _email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m =>
                m.RecipientEmail == "me@example.com"
                && m.UserId == resolvedId
                && m.Subject == "[Test] Hello"
                && m.HtmlBody.Contains("<strong>Hi</strong>")
                && m.TemplateName == ComposerSelfSendService.TemplateName
                && m.Category == MessageCategory.System),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            EmailAuditActions.EmailComposerSelfTestSent, Arg.Any<string>(), resolvedId, Arg.Any<string>(), resolvedId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SendMarkdownToSelf_AuditFailsAfterQueueing_KeepsSuccess()
    {
        GivenAddress("me@example.com");
        var failure = new InvalidOperationException("Audit unavailable");
        _audit.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(Task.FromException(failure));

        var result = await BuildController(signedIn: true)
            .SendMarkdownToSelf("Private subject", "Private message");

        result.Should().BeOfType<JsonResult>().Which.Value.Should().BeEquivalentTo(new { email = "me@example.com" });
        await _email.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        var log = _logger.ReceivedCalls()
            .Single(call => string.Equals(call.GetMethodInfo().Name, "Log", StringComparison.Ordinal)
                && Equals(call.GetArguments()[0], LogLevel.Critical))
            .GetArguments();
        log[3].Should().BeSameAs(failure);
        log[2]!.ToString().Should().Contain(UserId.ToString())
            .And.NotContain("Private subject").And.NotContain("Private message").And.NotContain("me@example.com");
    }

    [HumansFact]
    public async Task SendMarkdownToSelf_QueueFailure_PropagatesWithoutSuccessAudit()
    {
        GivenAddress("me@example.com");
        var failure = new InvalidOperationException("Queue unavailable");
        _email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(failure));

        var send = () => BuildController(signedIn: true)
            .SendMarkdownToSelf("Hello", "Body");

        (await send.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task SendMarkdownToSelf_NoSubject_UsesDefaultSubject()
    {
        GivenAddress("me@example.com");

        await BuildController(signedIn: true).SendMarkdownToSelf(null, "Body");

        await _email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.Subject == "[Test] Preview"), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendMarkdownToSelf_SignedOut_IsUnauthorized()
    {
        var result = await BuildController(signedIn: false)
            .SendMarkdownToSelf("Hello", "Body");

        result.Should().BeOfType<UnauthorizedResult>();
        await _email.DidNotReceiveWithAnyArgs().SendAsync(default!);
        await _audit.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    public enum UnavailableAccount { Deleted, LegacyTombstone }

    [HumansTheory]
    [Xunit.InlineData(UnavailableAccount.Deleted)]
    [Xunit.InlineData(UnavailableAccount.LegacyTombstone)]
    public async Task SendMarkdownToSelf_Tombstone_RefusesQueue(UnavailableAccount account)
    {
        var user = UserInfo.Create(new User
        {
            Id = UserId,
            Email = account == UnavailableAccount.LegacyTombstone ? "erased@deleted.local" : "me@example.org"
        }, [], [], null);
        if (account == UnavailableAccount.Deleted) user = user with { State = UserState.Deleted };
        _users.GetUserInfoAsync(UserId, Arg.Any<CancellationToken>()).Returns(user);

        var result = await BuildController(signedIn: true)
            .SendMarkdownToSelf("Hello", "Body");

        result.Should().BeOfType<UnprocessableEntityResult>();
        _email.ReceivedCalls().Should().BeEmpty();
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SendMarkdownToSelf_NoAddress_Is422()
    {
        GivenAddress(null);

        var result = await BuildController(signedIn: true)
            .SendMarkdownToSelf("Hello", "Body");

        result.Should().BeOfType<UnprocessableEntityResult>();
        await _email.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }

}
