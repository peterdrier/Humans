using NodaTime;

namespace Humans.Cron.Domain;

/// <summary>One run of one job: kept 90 days, so /Cron shows what ran across deploys.</summary>
internal sealed class CronRun
{
    public Guid Id { get; init; }

    public string JobId { get; init; } = "";

    public CronRunTrigger Trigger { get; init; }

    public Instant StartedAt { get; init; }

    public Instant? FinishedAt { get; set; }

    public CronRunResult Result { get; set; }

    /// <summary>The exception's type name only: messages can carry members' emails, so they stay in the logs.</summary>
    public string? ErrorType { get; set; }
}

internal enum CronRunTrigger
{
    Schedule,

    /// <summary>The app was down when the schedule fell due, so the run happened at the next start.</summary>
    CatchUp,

    RunNow,
}

internal enum CronRunResult
{
    Running,
    Succeeded,
    Failed,

    /// <summary>The previous run of the same job was still going, so this tick did nothing.</summary>
    Skipped,

    /// <summary>The app stopped mid-run.</summary>
    Interrupted,
}
