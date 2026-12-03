using System.Net;
using Humans.Base.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using AwesomeAssertions;
using Humans.Tickets.Contracts;
using NodaTime;
using Xunit;

namespace Humans.TicketTailor.Tests.Services;

public class TicketTailorServiceWriteTests
{
    [HumansFact]
    public async Task GenerateDiscountCodesAsync_UnreadableResponse_ThrowsWithoutRetry()
    {
        var handler = new RecordingHttpHandler();
        var content = handler.EnqueueResponse(HttpStatusCode.OK, "unexpected response");
        var service = TicketTailorTestHost.CreateService(handler);

        var generate = () => service.GenerateDiscountCodesAsync(
            new DiscountCodeSpec(1, DiscountType.Percentage, 25m, null), TestContext.Current.CancellationToken);

        var failure = await generate.Should().ThrowExactlyAsync<HttpRequestException>();
        failure.Which.InnerException.Should().BeOfType<System.Text.Json.JsonException>();
        handler.RequestCount.Should().Be(1);
        content.WasDisposed.Should().BeTrue();
    }

    [HumansFact]
    public async Task GenerateDiscountCodesAsync_Timeout_ThrowsHttpRequestException()
    {
        var handler = new RecordingHttpHandler();
        handler.EnqueueThrow(new TaskCanceledException("timed out"));
        var service = TicketTailorTestHost.CreateService(handler);

        var generate = () => service.GenerateDiscountCodesAsync(
            new DiscountCodeSpec(1, DiscountType.Percentage, 25m, null), TestContext.Current.CancellationToken);

        (await generate.Should().ThrowExactlyAsync<HttpRequestException>())
            .Which.InnerException.Should().BeOfType<TaskCanceledException>();
        handler.RequestCount.Should().Be(1);
    }

    [HumansTheory]
    [InlineData(DiscountType.Percentage, 25, "percentage", "price_percent", "25", false)]
    [InlineData(DiscountType.Percentage, 25, "percentage", "price_percent", "25", true)]
    [InlineData(DiscountType.Fixed, "25.25", "fixed_amount", "price", "2525", false)]
    [InlineData(DiscountType.Fixed, "25.25", "fixed_amount", "price", "2525", true)]
    public async Task GenerateDiscountCodesAsync_PostsDiscountFormsWithOptionalExpiry(
        DiscountType type, decimal value, string expectedType, string amountField, string expectedValue, bool withExpiry)
    {
        var handler = new RecordingHttpHandler();
        handler.EnqueueResponse(HttpStatusCode.Created, new { code = "NOBO-ONE" });
        handler.EnqueueResponse(HttpStatusCode.Created, new { code = "NOBO-TWO" });
        Instant? expiry = withExpiry ? Instant.FromUnixTimeSeconds(1794000000) : null;
        using var culture = new CultureScope("es");

        var service = TicketTailorTestHost.CreateService(handler);
        var codes = await service.GenerateDiscountCodesAsync(
            new DiscountCodeSpec(Count: 2, DiscountType: type, DiscountValue: value, ExpiresAt: expiry),
            TestContext.Current.CancellationToken);

        codes.Should().Equal("NOBO-ONE", "NOBO-TWO");
        handler.Requests.Should().HaveCount(2);
        foreach (var (request, body) in handler.Requests)
        {
            request.RequestUri!.ToString().Should().EndWith("/discounts");
            request.Content!.Headers.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");
            var fields = QueryHelpers.ParseQuery(body);
            fields["code"].ToString().Should().MatchRegex("^NOBO-[0-9A-F]{8}$");
            fields["name"].Should().Equal(fields["code"]);
            fields["type"].ToString().Should().Be(expectedType);
            fields[amountField].ToString().Should().Be(expectedValue);
            fields.Should().NotContainKey(type == DiscountType.Percentage ? "price" : "price_percent");
            if (withExpiry) fields["expires"].ToString().Should().Be("1794000000");
            else fields.Should().NotContainKey("expires");
        }
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task GenerateDiscountCodesAsync_RefusesSuccessfulResponseWithoutCode(string? code)
    {
        var handler = new RecordingHttpHandler();
        handler.EnqueueResponse(HttpStatusCode.Created, new { code });
        var service = TicketTailorTestHost.CreateService(handler);

        var generate = () => service.GenerateDiscountCodesAsync(
            new DiscountCodeSpec(1, DiscountType.Percentage, 25m, null), TestContext.Current.CancellationToken);

        var failure = await generate.Should().ThrowAsync<HttpRequestException>();
        failure.Which.Message.Should().Contain("missing required code");
        handler.RequestCount.Should().Be(1);
    }
}
