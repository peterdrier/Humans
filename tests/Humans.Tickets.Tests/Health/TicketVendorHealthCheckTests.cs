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
    public async Task CheckHealthAsync_VendorTimeout_ReportsDegraded()
    {
        var pending = new TaskCompletionSource<VendorEventSummaryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vendor = Substitute.For<ITicketVendorService>();
        vendor.GetEventSummaryAsync("event", TestContext.Current.CancellationToken).Returns(pending.Task);
        var logger = Substitute.For<ILogger<TicketVendorHealthCheck>>();
        var sut = new TicketVendorHealthCheck(vendor, Options.Create(new TicketVendorSettings
        {
            EventId = "event",
            ApiKey = "configured"
        }), logger);

        var probe = sut.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
        pending.SetCanceled();

        (await probe).Status.Should().Be(HealthStatus.Degraded);
    }
}
