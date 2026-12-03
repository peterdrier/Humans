using Humans.Google.Services;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Humans.Base.Interfaces;
using Humans.Google.Contracts;
using Humans.Google.Jobs;
using NSubstitute;

namespace Humans.Google.Tests;

public sealed class ProcessGoogleSyncOutboxJobTests
{
    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task Shutdown_JobDistinguishesRequestedCancellationFromDependencyFailure(bool requested)
    {
        using var shutdown = new CancellationTokenSource();
        var outbox = Substitute.For<IGoogleSyncOutboxProcessor>();
        var logger = new CapturingLogger<ProcessGoogleSyncOutboxJob>();
        var failure = new OperationCanceledException(shutdown.Token);
        outbox.ProcessQueuedAsync(shutdown.Token).Returns(async _ =>
        {
            if (requested) await shutdown.CancelAsync();
            throw failure;
        });
        var job = new ProcessGoogleSyncOutboxJob(outbox, logger);

        var error = await Xunit.Record.ExceptionAsync(() => job.ExecuteAsync(shutdown.Token));

        error.Should().BeSameAs(failure);
        if (requested)
        {
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Exception == null);
            logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        }
        else
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Exception == failure);
    }
}
