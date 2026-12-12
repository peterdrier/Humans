using AwesomeAssertions;
using Humans.TicketTailor.Services;
using Humans.Tickets.Contracts;

namespace Humans.TicketTailor.Tests.Services;

public class StubTicketVendorServiceTests
{
    [HumansFact]
    public async Task GetEventSummaryAsync_StubEvent_ReportsDemoSales()
    {
        var stub = new StubTicketVendorService();

        var summary = await stub.GetEventSummaryAsync("stub-event");

        summary.Should().Be(new VendorEventSummaryDto("Demo Event (Stub)", 2000, 600, 1400));
    }
}
