using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Humans.HiEvents.Controllers;
using Humans.HiEvents.Services;
using Humans.Tickets.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Humans.HiEvents.Tests;

public class HiEventsWebhookControllerTests
{
    private const string Secret = "whsec";
    private const string OrderBody = """{"event_type":"order.updated","payload":{"id":42,"event_id":7}}""";

    private readonly ITicketingPlatformEvents _events = Substitute.For<ITicketingPlatformEvents>();
    private readonly TestCallerContext _caller = new(new HttpContextAccessor());

    [HumansFact]
    public async Task SignedOrderEvent_NudgesTicketsWithThePlatformOrderId()
    {
        var result = await Controller(OrderBody, Sign(OrderBody)).Receive();

        result.Should().BeOfType<OkResult>();
        await _events.Received(1).PlatformOrderChangedAsync("hievents", "7:42", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Receive_SignedOrderEvent_NudgesAsSystem()
    {
        string? seen = null;
        _events.When(e => e.PlatformOrderChangedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Do(_ => seen = _caller.SystemName);

        await Controller(OrderBody, Sign(OrderBody)).Receive();

        seen.Should().Be(nameof(HiEventsWebhookController));
    }

    [HumansFact]
    public async Task Receive_SignedNonOrderEvent_IsIgnored()
    {
        const string body = """{"event_type":"attendee.updated","payload":{"id":5,"event_id":7}}""";

        var result = await Controller(body, Sign(body)).Receive();

        result.Should().BeOfType<OkResult>();
        await _events.DidNotReceiveWithAnyArgs().PlatformOrderChangedAsync(default!, default!);
    }

    [HumansFact]
    public async Task Receive_BadSignature_IsUnauthorized()
    {
        var result = await Controller(OrderBody, Sign("other body")).Receive();

        result.Should().BeOfType<UnauthorizedResult>();
        await _events.DidNotReceiveWithAnyArgs().PlatformOrderChangedAsync(default!, default!);
    }

    [HumansFact]
    public async Task Receive_UnsetSecret_Is503()
    {
        var result = await Controller(OrderBody, Sign(OrderBody), secret: "").Receive();

        result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        await _events.DidNotReceiveWithAnyArgs().PlatformOrderChangedAsync(default!, default!);
    }

    private HiEventsWebhookController Controller(string body, string signature, string secret = Secret)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.Headers["Signature"] = signature;

        return new HiEventsWebhookController(
            Options.Create(new HiEventsSettings { WebhookSecret = secret }),
            _events,
            _caller,
            NullLogger<HiEventsWebhookController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };
    }

    private static string Sign(string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(body)));
}
