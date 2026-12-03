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

/// <summary>One contributed job as Cron sees it.</summary>
internal sealed record CronJob(
    string Id, string Section, Type JobType, string Cron, CronExpression? Schedule, CronJobState State, string? Problem)
{
    /// <summary>The first time the schedule falls due after <paramref name="after"/>, or null when it never does.</summary>
    public Instant? NextAfter(Instant after) =>
        Schedule?.GetNextOccurrence(after.ToDateTimeUtc()) is { } next ? Instant.FromDateTimeUtc(next) : null;

    /// <summary>Whether the schedule fell due in (<paramref name="from"/>, <paramref name="to"/>].</summary>
    public bool FellDueBetween(Instant from, Instant to) => NextAfter(from) is { } next && next <= to;
}

/// <summary>Every job sections contribute, read once at start-up.</summary>
internal sealed class CronJobs
{
    public CronJobs(IEnumerable<ISectionJobs> contributors, IServiceProvider services)
    {
        All = [.. contributors
            .SelectMany(c => c.Jobs(services).Select(d => Describe(SectionOf(c), d)))
            .OrderBy(j => j.Section, StringComparer.Ordinal)
            .ThenBy(j => j.Id, StringComparer.Ordinal)];
    }

    public IReadOnlyList<CronJob> All { get; }

    public IEnumerable<CronJob> Scheduled => All.Where(j => j.State == CronJobState.Scheduled);

    public CronJob? Find(string id) => All.FirstOrDefault(j => string.Equals(j.Id, id, StringComparison.Ordinal));

    /// <summary>A job Cron can start by hand: it runs here, scheduled or switched off.</summary>
    public CronJob? FindRunnable(string id) =>
        Find(id) is { State: CronJobState.Scheduled or CronJobState.Off } job ? job : null;

    internal static CronJob Describe(string section, RecurringJobDescriptor d)
    {
        if (!CronJobIds.All.Contains(d.Id))
            return new(d.Id, section, d.JobType, d.Cron, null, CronJobState.Hangfire, null);
        if (!typeof(IRecurringJob).IsAssignableFrom(d.JobType))
            return new(d.Id, section, d.JobType, d.Cron, null, CronJobState.Broken,
                $"{d.JobType.Name} does not implement IRecurringJob.");
        if (string.IsNullOrWhiteSpace(d.Cron))
            return new(d.Id, section, d.JobType, d.Cron, null, CronJobState.Off, null);
        if (!CronExpression.TryParse(d.Cron, out var schedule))
            return new(d.Id, section, d.JobType, d.Cron, null, CronJobState.Broken, $"'{d.Cron}' is not a cron expression.");
        return new(d.Id, section, d.JobType, d.Cron, schedule, CronJobState.Scheduled, null);
    }

    private static string SectionOf(ISectionJobs contributor) =>
        contributor.GetType().Assembly.GetName().Name!.Replace("Humans.", "", StringComparison.Ordinal);
}
