using System.Diagnostics.Metrics;
using Hangfire.Server;

namespace Humans.Web.Services;

/// <summary>
/// Counts every Hangfire job run as <c>humans.job_runs_total</c>, tagged with the recurring job id
/// (the job type name for one-off jobs) and success or failure, so no job records its own run.
/// </summary>
internal sealed class JobRunMetricsFilter : IServerFilter
{
    private static readonly Counter<long> JobRuns = new Meter("Humans.Metrics").CreateCounter<long>(
        "humans.job_runs_total",
        description: "Total background job runs");

    public void OnPerforming(PerformingContext context)
    {
    }

    public void OnPerformed(PerformedContext context)
    {
        // A run cut short by shutdown has no outcome; Hangfire retries it.
        if (context.Canceled || context.CancellationToken.ShutdownToken.IsCancellationRequested)
            return;

        var job = context.GetJobParameter<string>("RecurringJobId", allowStale: true)
            ?? context.BackgroundJob.Job.Type.Name;
        JobRuns.Add(1,
            new KeyValuePair<string, object?>("job", job),
            new KeyValuePair<string, object?>("result", context.Exception is null ? "success" : "failure"));
    }
}
