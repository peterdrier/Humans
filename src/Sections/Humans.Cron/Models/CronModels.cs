using Humans.Cron.Domain;
using Humans.Cron.Services;
using NodaTime;

namespace Humans.Cron.Models;

/// <summary>This host runs no scheduled jobs.</summary>
internal enum CronScheduleState { Off }

/// <summary>The tabs on <c>/Cron</c>: every job, or one agenda view.</summary>
internal enum CronTab
{
    All,
    Daily,
    Weekly,
    Often,
}

internal sealed record CronOverview(IReadOnlyList<CronJobRow> Jobs, bool SchedulerEnabled)
{
    public CronTab Tab { get; init; }
}

internal sealed record CronJobRuns(CronJobRow Job, IReadOnlyList<CronRunRow> Runs);

internal sealed record CronJobRow(
    string Id,
    string Section,
    string Cron,
    CronJobState State,
    string? Problem,
    Instant? NextRunAt,
    bool IsRunning,
    bool CanRunNow,
    CronRunRow? LastRun,
    string Description,
    CronTiming Timing);

/// <summary>One run in an agenda view: when it falls in org time, and the job.</summary>
internal sealed record CronAgendaRow(LocalDateTime At, CronJobRow Job);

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
        CronJobState.Off => "No schedule",
        _ => "Broken",
    };

    public static string Label(CronRunTrigger trigger) => trigger switch
    {
        CronRunTrigger.Schedule => "Schedule",
        CronRunTrigger.CatchUp => "Missed while down",
        _ => "Run now",
    };
}
