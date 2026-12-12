using AwesomeAssertions;
using Humans.Pretix.Controllers;
using Humans.Tickets.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Humans.Pretix.Tests;

public class PretixWebhookControllerTests
{
    private readonly ITicketingPlatformEvents _events = Substitute.For<ITicketingPlatformEvents>();
    private readonly TestCallerContext _caller = new(new HttpContextAccessor());

    private PretixWebhookController Controller(string secret = "s3cret")
    {
        var settings = PretixTestHost.Settings();
        settings.WebhookSecret = secret;
        return new PretixWebhookController(
            _events, _caller, Options.Create(settings), NullLogger<PretixWebhookController>.Instance);
    }

    private static PretixWebhookController.PretixNotification Paid(string organizer = "nobodies") =>
        new(organizer, "nowhere2027", "ABC23");

    [HumansFact]
    public async Task MatchingSecret_NudgesTicketsWithThePlatformOrderId()
    {
        var result = await Controller().Receive("s3cret", Paid());

        result.Should().BeOfType<OkResult>();
        await _events.Received(1).PlatformOrderChangedAsync("pretix", "nowhere2027/ABC23", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Receive_MatchingSecret_NudgesAsSystem()
    {
        string? seen = null;
        _events.When(e => e.PlatformOrderChangedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => seen = _caller.SystemName);

        await Controller().Receive("s3cret", Paid());

        seen.Should().Be(nameof(PretixWebhookController));
    }

    [HumansFact]
    public async Task Receive_WrongSecret_IsNotFound()
    {
        var result = await Controller().Receive("guess", Paid());

        result.Should().BeOfType<NotFoundResult>();
        await _events.DidNotReceiveWithAnyArgs().PlatformOrderChangedAsync(default!, default!);
    }

    [HumansFact]
    public async Task UnsetSecret_Is503()
    {
        var result = await Controller(secret: "").Receive("", Paid());

        result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(503);
        await _events.DidNotReceiveWithAnyArgs().PlatformOrderChangedAsync(default!, default!);
    }

    [HumansFact]
    public async Task Receive_AnotherOrganizer_IsIgnored()
    {
        var result = await Controller().Receive("s3cret", Paid("someone-else"));

        result.Should().BeOfType<OkResult>();
        await _events.DidNotReceiveWithAnyArgs().PlatformOrderChangedAsync(default!, default!);
    }

    [HumansFact]
    public async Task Receive_OrderlessNotification_IsIgnored()
    {
        var result = await Controller().Receive(
            "s3cret", new("nobodies", "nowhere2027", null));

        result.Should().BeOfType<OkResult>();
        await _events.DidNotReceiveWithAnyArgs().PlatformOrderChangedAsync(default!, default!);
    }
}
