using Cronos;
using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Cron.Services;

/// <summary>Where a contributed job stands with Cron.</summary>
internal enum CronJobState
{
    /// <summary>Cron runs it on its schedule.</summary>
    Scheduled,

    /// <summary>Hangfire still runs it.</summary>
    Hangfire,

    /// <summary>Contributed with no schedule: it never runs on its own.</summary>
    Off,

    /// <summary>Cron should run it but cannot: the reason is in <see cref="CronJob.Problem"/>.</summary>
    Broken,
}

/// <summary>Which agenda view on <c>/Cron</c> a job belongs to.</summary>
internal enum CronCadence
{
    /// <summary>No schedule, or one that falls due less than once a week.</summary>
    None,

    /// <summary>More than once a day.</summary>
    Often,

    /// <summary>Once every day.</summary>
    Daily,

    /// <summary>Some days of the week.</summary>
    Weekly,
}

/// <summary>
/// When a job runs over the coming week, in org time: <see cref="Every"/> says in words how often an often job runs,
/// <see cref="Times"/> lists each run of a daily or weekly job.
/// </summary>
internal sealed record CronTiming(CronCadence Cadence, string? Every, IReadOnlyList<LocalDateTime> Times)
{
    public static readonly CronTiming None = new(CronCadence.None, null, []);
}

/// <summary>
/// One contributed job as Cron sees it. <see cref="Schedule"/> is parsed for jobs Hangfire still runs too, so the
/// agenda views show them.
/// </summary>
internal sealed record CronJob(
    string Id, string Section, Type JobType, string Cron, CronExpression? Schedule, CronJobState State, string? Problem,
    string Description)
{
    /// <summary>The first time the schedule falls due after <paramref name="after"/>, or null when it never does.</summary>
    public Instant? NextAfter(Instant after) => Schedule?.GetNextOccurrence(after.ToDateTimeUtc()) is { } next ? Instant.FromDateTimeUtc(next) : null;

    /// <summary>Whether the schedule fell due in (<paramref name="from"/>, <paramref name="to"/>].</summary>
    public bool FellDueBetween(Instant from, Instant to) => NextAfter(from) is { } next && next <= to;

    /// <summary>Sorts the job into an agenda view from its runs in the week after <paramref name="from"/>.</summary>
    public CronTiming Timing(Instant from, DateTimeZone zone)
    {
        if (Schedule is null)
            return CronTiming.None;
        var start = from.ToDateTimeUtc();
        var runs = Schedule.GetOccurrences(start, start.AddDays(7), fromInclusive: false, toInclusive: true)
            .Select(Instant.FromDateTimeUtc).ToList();
        var local = runs.Select(r => r.InZone(zone).LocalDateTime).ToList();
        if (runs.Count > 7)
            return new(CronCadence.Often, Every(runs), []);
        if (runs.Count == 7 && local.Select(t => t.Date).Distinct().Count() == 7)
            return new(CronCadence.Daily, null, local);
        return runs.Count == 0 ? CronTiming.None : new(CronCadence.Weekly, null, local);
    }

    private static string Every(List<Instant> runs)
    {
        var gaps = runs.Zip(runs.Skip(1), (a, b) => b - a).Distinct().ToList();
        if (gaps.Count > 1)
            return runs.Count % 7 == 0 ? $"{runs.Count / 7} times a day" : $"{runs.Count} times a week";
        var minutes = (int)gaps[0].TotalMinutes;
        return minutes switch
        {
            1 => "Every minute",
            60 => "Every hour",
            _ when minutes % 60 == 0 => $"Every {minutes / 60} hours",
            _ => $"Every {minutes} minutes",
        };
    }
}

/// <summary>Every job sections contribute, read once at start-up.</summary>
internal sealed class CronJobs
{
    public CronJobs(IEnumerable<ISectionJobs> contributors, IServiceProvider services)
    {
        All =
        [
            .. contributors
                .SelectMany(c => c.Jobs(services).Select(d => Describe(SectionOf(c), d)))
                .OrderBy(j => j.Section, StringComparer.Ordinal)
                .ThenBy(j => j.Id, StringComparer.Ordinal)
        ];
    }

    public IReadOnlyList<CronJob> All { get; }

    public IEnumerable<CronJob> Scheduled => All.Where(j => j.State == CronJobState.Scheduled);

    public CronJob? Find(string id) => All.FirstOrDefault(j => string.Equals(j.Id, id, StringComparison.Ordinal));

    /// <summary>A job Cron can start by hand: it runs here, scheduled or switched off.</summary>
    public CronJob? FindRunnable(string id) => Find(id) is { State: CronJobState.Scheduled or CronJobState.Off } job ? job : null;

    internal static CronJob Describe(string section, RecurringJobDescriptor d)
    {
        var schedule = CronExpression.TryParse(d.Cron, out var parsed) ? parsed : null;
        CronJob Job(CronJobState state, string? problem = null) => new(d.Id, section, d.JobType, d.Cron, schedule, state, problem, d.Description);

        if (!CronJobIds.All.Contains(d.Id))
            return Job(CronJobState.Hangfire);
        if (!typeof(IRecurringJob).IsAssignableFrom(d.JobType))
            return Job(CronJobState.Broken, $"{d.JobType.Name} does not implement IRecurringJob.");
        if (string.IsNullOrWhiteSpace(d.Cron))
            return Job(CronJobState.Off);
        return schedule is null ? Job(CronJobState.Broken, $"'{d.Cron}' is not a cron expression.") : Job(CronJobState.Scheduled);
    }

    private static string SectionOf(ISectionJobs contributor) => contributor.GetType().Assembly.GetName().Name!.Replace("Humans.", "", StringComparison.Ordinal);
}
