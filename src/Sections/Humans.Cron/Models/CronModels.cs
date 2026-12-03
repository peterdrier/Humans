using Humans.Cron.Domain;
using Humans.Cron.Services;
using NodaTime;

namespace Humans.Cron.Models;

internal sealed record CronOverview(IReadOnlyList<CronJobRow> Jobs, bool SchedulerEnabled);

internal sealed record CronJobRuns(CronJobRow Job, IReadOnlyList<CronRunRow> Runs);

internal sealed record CronJobRow(
    string Id,
    string Section,
    string Cron,
    CronJobState State,
    string? Problem,
    Instant? NextRunAt,
    bool IsRunning,
    CronRunRow? LastRun);

internal sealed record CronRunRow(
    Instant StartedAt, Duration? Took, CronRunTrigger Trigger, CronRunResult Result, string? ErrorType);

internal static class CronFormat
{
    public static string Took(Duration? took)
    {
        if (took is not { } d)
            return "";
        if (d.TotalSeconds < 1)
            return "under 1 s";
        if (d.TotalMinutes < 1)
            return $"{(int)d.TotalSeconds} s";
        if (d.TotalHours < 1)
            return $"{(int)d.TotalMinutes} min {d.Seconds} s";
        return $"{(int)d.TotalHours} h {d.Minutes} min";
    }

    public static string Label(CronJobState state) => state switch
    {
        CronJobState.Scheduled => "On schedule",
        CronJobState.Hangfire => "Hangfire",
        CronJobState.Off => "Off",
        _ => "Broken",
    };

    public static string Label(CronRunTrigger trigger) => trigger switch
    {
        CronRunTrigger.Schedule => "Schedule",
        CronRunTrigger.CatchUp => "Missed while down",
        _ => "Run now",
    };
}
