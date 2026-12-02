using System.Diagnostics.Metrics;
using AwesomeAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.Storage;
using Humans.Web.Services;
using NSubstitute;

namespace Humans.Web.Tests.Services;

public class JobRunMetricsFilterTests
{
    [HumansTheory]
    [Xunit.InlineData(false, false, "success")]
    [Xunit.InlineData(true, false, "failure")]
    [Xunit.InlineData(false, true, null)]
    public void OnPerformed_CountsRunByRecurringJobId(bool failed, bool canceled, string? expected)
    {
        var jobId = Guid.NewGuid().ToString();
        var recurringId = $"test-job-{jobId}";
        var connection = Substitute.For<IStorageConnection>();
        connection.GetJobParameter(jobId, "RecurringJobId").Returns($"\"{recurringId}\"");
        var perform = new PerformContext(
            Substitute.For<JobStorage>(), connection,
            new BackgroundJob(jobId, Job.FromExpression(() => Console.WriteLine()), DateTime.UtcNow),
            Substitute.For<IJobCancellationToken>());
        var runs = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, observer) =>
        {
            if (instrument.Meter.Name is "Humans.Metrics" && instrument.Name is "humans.job_runs_total")
                observer.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var tagged = tags.ToArray().ToDictionary(t => t.Key, t => (string)t.Value!, StringComparer.Ordinal);
            if (string.Equals(tagged["job"], recurringId, StringComparison.Ordinal)) runs.Add(tagged["result"]);
        });
        listener.Start();

        new JobRunMetricsFilter().OnPerformed(new PerformedContext(
            perform, null, canceled, failed ? new InvalidOperationException("boom") : null));

        runs.Should().BeEquivalentTo(expected is null ? [] : new[] { expected });
    }
}
