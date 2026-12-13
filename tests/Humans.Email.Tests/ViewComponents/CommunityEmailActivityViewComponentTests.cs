using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Email.Services;
using Humans.Email.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Humans.Email.Tests.ViewComponents;

public sealed class CommunityEmailActivityViewComponentTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 6, 1, 12, 0);

    private readonly IEmailOutboxManagement _outbox = Substitute.For<IEmailOutboxManagement>();

    [HumansFact]
    public async Task InvokeAsync_Admin_CountsSendsOnCompleteUtcDays()
    {
        var today = Now.InUtc().Date;
        _outbox.GetDailySendCountsAsync().Returns(new DailySendCountsDto(
        [
            new(today.PlusDays(-29), 3, 0),
            new(today.PlusDays(-28), 5, 2),
            new(today.PlusDays(-1), 0, 6),
            new(today, 8, 0),
        ], []));

        var result = await Build(allowed: true).InvokeAsync();

        var tag = result.Should().BeOfType<HtmlContentViewComponentResult>().Which.EncodedContent
            .Should().BeOfType<TagBuilder>().Which;
        tag.Attributes["data-counts"]!.Split(',').Should().Equal(["5", .. Enumerable.Repeat("0", 27)]);
        tag.Attributes["data-latest"].Should().Be(today.ToDate());
    }

    [HumansFact]
    public async Task InvokeAsync_NonAdmin_SkipsActivityRead()
    {
        var result = await Build(allowed: false).InvokeAsync();

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        await _outbox.DidNotReceiveWithAnyArgs().GetDailySendCountsAsync();
    }

    [HumansFact]
    public async Task InvokeAsync_UnavailableOutbox_OmitsCounts()
    {
        _outbox.GetDailySendCountsAsync().ThrowsAsync(new InvalidOperationException("The read failed."));

        var result = await Build(allowed: true).InvokeAsync();

        var tag = result.Should().BeOfType<HtmlContentViewComponentResult>().Which.EncodedContent
            .Should().BeOfType<TagBuilder>().Which;
        tag.Attributes.Should().Contain("data-community-unavailable", "Emails sent");
        tag.Attributes.Should().NotContainKey("data-counts");
    }

    private CommunityEmailActivityViewComponent Build(bool allowed)
    {
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.AdminOnly)
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        return new CommunityEmailActivityViewComponent(
            authorization, _outbox, new FakeClock(Now), NullLogger<CommunityEmailActivityViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext() },
            },
        };
    }
}
