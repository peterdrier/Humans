using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Cron.Services;
using NodaTime;

namespace Humans.Cron.Tests;

public sealed class CronJobsTests
{
    private sealed class Job : IRecurringJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static CronJob Describe(string id, Type type, string cron) =>
        CronJobs.Describe("Test", new RecurringJobDescriptor(id, type, cron));

    [HumansFact]
    public void Describe_IdNotMoved_LeftToHangfire() =>
        Describe("some-hangfire-job", typeof(Job), "0 * * * *").State.Should().Be(CronJobState.Hangfire);

    [HumansFact]
    public void Describe_MovedWithCron_Scheduled() =>
        Describe("cron-runs-prune", typeof(Job), "50 3 * * *").State.Should().Be(CronJobState.Scheduled);

    [HumansFact]
    public void Describe_EmptyCron_Off() =>
        Describe("cron-runs-prune", typeof(Job), "").State.Should().Be(CronJobState.Off);

    [HumansFact]
    public void Describe_BadCron_Broken() =>
        Describe("cron-runs-prune", typeof(Job), "every day").State.Should().Be(CronJobState.Broken);

    [HumansFact]
    public void Describe_NotARecurringJob_Broken() =>
        Describe("cron-runs-prune", typeof(string), "50 3 * * *").State.Should().Be(CronJobState.Broken);

    [HumansFact]
    public void FellDueBetween_DueTimeInside_True()
    {
        var job = Describe("cron-runs-prune", typeof(Job), "50 3 * * *");
        var from = Instant.FromUtc(2026, 12, 1, 3, 0);

        job.FellDueBetween(from, Instant.FromUtc(2026, 12, 1, 4, 0)).Should().BeTrue();
        job.FellDueBetween(from, Instant.FromUtc(2026, 12, 1, 3, 49)).Should().BeFalse();
    }
}
