using System.Text.Json.Nodes;
using System.Net;
using AwesomeAssertions;
using Humans.Tickets.Contracts;

namespace Humans.TicketTailor.Tests.Services;

public class TicketTailorServiceTests
{
    [HumansFact]
    public Task GetEventSummary_ApiError_ThrowsHttpRequestException() =>
        AssertApiErrorThrowsAsync(service => service.GetEventSummaryAsync("ev_test"));

    [HumansFact]
    public Task GenerateDiscountCodes_ApiError_ThrowsHttpRequestException() =>
        AssertApiErrorThrowsAsync(service => service.GenerateDiscountCodesAsync(
            new DiscountCodeSpec(Count: 1, DiscountType: DiscountType.Percentage, DiscountValue: 25m, ExpiresAt: null)));

    private static async Task AssertApiErrorThrowsAsync(Func<ITicketVendorService, Task> operation)
    {
        var handler = new RecordingHttpHandler();
        handler.EnqueueResponse(HttpStatusCode.Unauthorized, new { error = "Invalid API key" });

        var service = TicketTailorTestHost.CreateService(handler);
        Func<Task> act = () => operation(service);

        await act.Should().ThrowExactlyAsync<HttpRequestException>();
    }

    [HumansTheory]
    [Xunit.InlineData(0)]
    [Xunit.InlineData(96)]
    public async Task GetEventSummaryAsync_ParsesEventResponse(int issued)
    {
        var handler = new RecordingHttpHandler();
        var responseContent = handler.EnqueueResponse(HttpStatusCode.OK, new
        {
            name = "Elsewhere 2026",
            total_holds = 0,
            total_issued_tickets = issued,
            total_orders = 88,
            ticket_types = new[]
            {
                new { quantity_total = 2000, quantity_issued = 86 },
                new { quantity_total = 500, quantity_issued = 6 },
                new { quantity_total = 500, quantity_issued = 4 },
            },
            ticket_groups = new[]
            {
                new { name = "Main tickets", max_quantity = 2000 },
            },
        });

        var service = TicketTailorTestHost.CreateService(handler);
        var summary = await service.GetEventSummaryAsync("ev_test");

        summary.EventName.Should().Be("Elsewhere 2026");
        responseContent.WasDisposed.Should().BeTrue();
        summary.TotalCapacity.Should().Be(2000);
        summary.TicketsSold.Should().Be(issued);
        summary.TicketsRemaining.Should().Be(2000 - issued);
    }

    [HumansFact]
    public async Task GetEventSummaryAsync_MissingEvent_Throws()
    {
        var handler = new RecordingHttpHandler();
        var content = handler.EnqueueResponse(HttpStatusCode.OK, null);
        var service = TicketTailorTestHost.CreateService(handler);

        var load = () => service.GetEventSummaryAsync("ev_test");

        await load.Should().ThrowAsync<HttpRequestException>();
        content.WasDisposed.Should().BeTrue();
    }

    [HumansTheory]
    [Xunit.InlineData("name", null)]
    [Xunit.InlineData("name", "null")]
    [Xunit.InlineData("name", "\" \"")]
    [Xunit.InlineData("total_issued_tickets", null)]
    [Xunit.InlineData("total_issued_tickets", "null")]
    [Xunit.InlineData("total_issued_tickets", "\"many\"")]
    public async Task GetEventSummaryAsync_RejectsIncompleteEventSummary(string field, string? jsonValue)
    {
        var document = JsonNode.Parse("""{"name":"Elsewhere 2026","total_issued_tickets":0,"ticket_groups":[]}""")!.AsObject();
        if (jsonValue is null) document.Remove(field);
        else document[field] = JsonNode.Parse(jsonValue);
        var handler = new RecordingHttpHandler();
        var content = handler.EnqueueResponse(HttpStatusCode.OK, document);
        var service = TicketTailorTestHost.CreateService(handler);

        var load = () => service.GetEventSummaryAsync("ev_test");

        await load.Should().ThrowAsync<HttpRequestException>();
        content.WasDisposed.Should().BeTrue();
    }

    [HumansFact]
    public async Task GetEventSummaryAsync_NoGroups_UsesTicketTypeTotals()
    {
        var handler = new RecordingHttpHandler();
        handler.EnqueueResponse(HttpStatusCode.OK, new
        {
            name = "Elsewhere 2026",
            total_issued_tickets = 10,
            ticket_types = new[] { new { quantity_total = 300 }, new { quantity_total = 200 } },
            ticket_groups = Array.Empty<object>(),
        });

        var service = TicketTailorTestHost.CreateService(handler);
        var summary = await service.GetEventSummaryAsync("ev_test");

        summary.TotalCapacity.Should().Be(500);
        summary.TicketsRemaining.Should().Be(490);
    }

    [HumansFact]
    public async Task ApiKey_IsSentAsBasicAuthOnlyWhenPresent()
    {
        var withKey = new RecordingHttpHandler();
        withKey.EnqueueResponse(HttpStatusCode.OK, new { name = "Test Event", total_issued_tickets = 0 });
        var withoutKey = new RecordingHttpHandler();
        withoutKey.EnqueueResponse(HttpStatusCode.OK, new { name = "Test Event", total_issued_tickets = 0 });

        await TicketTailorTestHost.CreateService(withKey, apiKey: "sk_test")
            .GetEventSummaryAsync("ev_test");
        await TicketTailorTestHost.CreateService(withoutKey, apiKey: "")
            .GetEventSummaryAsync("ev_test");

        var auth = withKey.Requests.Single().Request.Headers.Authorization;
        auth!.Scheme.Should().Be("Basic");
        auth.Parameter.Should().Be(Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("sk_test:")));
        withoutKey.Requests.Single().Request.Headers.Authorization.Should().BeNull();
    }
}
