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
        CronJobs.Describe("Test", new RecurringJobDescriptor(id, type, cron, ""));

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

    // Wednesday 2 December 2026, 12:00 UTC; Madrid is UTC+1.
    private static readonly Instant Wednesday = Instant.FromUtc(2026, 12, 2, 12, 0);

    private static CronTiming Timing(string cron) =>
        Describe("some-hangfire-job", typeof(Job), cron).Timing(Wednesday, FixedOrgTimeZone.Madrid.Zone);

    [HumansFact]
    public void Timing_OnceADay_DailyAtMadridTime()
    {
        var timing = Timing("15 3 * * *");

        timing.Cadence.Should().Be(CronCadence.Daily);
        timing.Times[0].TimeOfDay.Should().Be(new LocalTime(4, 15));
    }

    [HumansFact]
    public void Timing_SomeDays_WeeklyWithEachRun()
    {
        var timing = Timing("0 5 * * 1,4");

        timing.Cadence.Should().Be(CronCadence.Weekly);
        timing.Times.Select(t => t.DayOfWeek).Should().BeEquivalentTo([IsoDayOfWeek.Monday, IsoDayOfWeek.Thursday]);
    }

    [HumansTheory]
    [Xunit.InlineData("*/10 * * * *", "Every 10 minutes")]
    [Xunit.InlineData("0 * * * *", "Every hour")]
    [Xunit.InlineData("17 */2 * * *", "Every 2 hours")]
    [Xunit.InlineData("0 */5 * * *", "5 times a day")]
    public void Timing_SeveralADay_OftenInWords(string cron, string every)
    {
        var timing = Timing(cron);

        timing.Cadence.Should().Be(CronCadence.Often);
        timing.Every.Should().Be(every);
    }

    [HumansFact]
    public void Timing_NoSchedule_None() => Timing("").Cadence.Should().Be(CronCadence.None);
}
