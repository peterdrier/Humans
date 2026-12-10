namespace Humans.Base.Interfaces;

/// <summary>
/// One job a section owns: its id, the type Cron resolves from DI to run it, and its cron.
/// </summary>
/// <remarks>
/// Run history is kept by id, so an id never changes. Keep the section-first convention
/// (<c>teams-system-sync</c>).
///
/// An empty <paramref name="Cron"/> means no schedule: the job runs only when its section starts it
/// through <see cref="ICronRunNow"/>, and its <paramref name="JobType"/> need not be an
/// <see cref="IRecurringJob"/>. A scheduled job's type must be one.
///
/// <paramref name="Description"/> is a short Markdown explainer of what the job does, shown on <c>/Cron</c>.
/// </remarks>
public sealed record RecurringJobDescriptor(string Id, Type JobType, string Cron, string Description);

/// <summary>The jobs a section owns. Cron runs the merged set.</summary>
public interface ISectionJobs : ISectionContribution
{
    /// <summary>The section's jobs, built at registration time.</summary>
    /// <param name="services">Root provider — resolve <c>IConfiguration</c> or
    /// <c>ConfigurationRegistry</c> from it for cron values that come from settings.</param>
    IEnumerable<RecurringJobDescriptor> Jobs(IServiceProvider services);
}
