using AwesomeAssertions;
using Humans.Tickets.Contracts;
using Humans.Tickets.Health;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Humans.Tickets.Tests.Health;

public class TicketVendorHealthCheckTests
{
    [HumansFact]
    public async Task CheckHealthAsync_VendorTimeout_ReportsUnhealthy()
    {
        var timeout = new HttpRequestException("TicketTailor GetEventSummaryAsync: timed out.",
            new TaskCanceledException("timed out"));
        var vendor = Substitute.For<ITicketVendorService>();
        vendor.GetEventSummaryAsync("event", TestContext.Current.CancellationToken)
            .Returns(Task.FromException<VendorEventSummaryDto>(timeout));
        var logger = Substitute.For<ILogger<TicketVendorHealthCheck>>();
        var sut = new TicketVendorHealthCheck(vendor, Options.Create(new TicketVendorSettings
        {
            EventId = "event",
            ApiKey = "configured",
        }), logger);

        var probe = await sut.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        probe.Status.Should().Be(HealthStatus.Unhealthy);
        probe.Exception.Should().BeSameAs(timeout);
    }
}
