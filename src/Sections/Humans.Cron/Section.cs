using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Configuration;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Cron.Controllers;
using Humans.Cron.Data;
using Humans.Cron.Domain;
using Humans.Cron.Jobs;
using Humans.Cron.Mcp;
using Humans.Cron.Models;
using Humans.Cron.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

[assembly: Humans.Base.Demo.NoDemoStory("Runs come from the jobs themselves, which run on every non-production host.")]

namespace Humans.Cron;

/// <summary>
/// Runs the jobs sections contribute, on their cron schedules or when a section starts one, and keeps 90 days of runs.
/// No GDPR contributor: a run holds a job id, times and an exception
/// type, never anything about a member.
/// </summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionConfiguration, ISectionHealthChecks, ISectionJobs
{
    private const string SchedulerEnabledKey = "Cron:SchedulerEnabled";

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string> { [CronScheduleState.Off] = "bg-warning text-dark" });

        services.AddSectionDbContext<CronDbContext>(sentinelTable: "cron_runs");
        services.AddScoped<ICronRepository, Repository>();
        services.AddScoped<ICronService, CronService>();

        var schedulerEnabled = configuration.GetValue(SchedulerEnabledKey, defaultValue: true);
        services.AddSingleton(new CronSettings(schedulerEnabled));
        services.AddSingleton<CronJobs>();
        services.AddSingleton<CronRunner>();
        services.AddSingleton<ICronRunNow, CronRunNow>();
        if (schedulerEnabled)
        {
            services.AddSingleton<CronScheduler>();
            services.AddHostedService(sp => sp.GetRequiredService<CronScheduler>());
        }

        services.AddScoped<CronRunsPruneJob>();
        services.AddSingleton<IAuditActionContributor, CronAuditActions>();
        services.AddMcpServer().WithTools<CronTool>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [CronRunResult.Running] = "bg-info text-dark",
            [CronRunResult.Succeeded] = "bg-success",
            [CronRunResult.Failed] = "bg-danger",
            [CronRunResult.Skipped] = "bg-secondary",
            [CronRunResult.Interrupted] = "bg-warning text-dark",
            [CronJobState.Scheduled] = "bg-success",
            [CronJobState.Off] = "bg-light text-dark",
            [CronJobState.Broken] = "bg-danger",
        });
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<CronController>("Cron", nameof(CronController.Index), "fa-solid fa-clock-rotate-left", PolicyNames.BoardOrAdmin),
        ]),
    ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry) =>
        configuration.GetSettingValue(registry, SchedulerEnabledKey, "Cron", defaultValue: true);

    void ISectionHealthChecks.AddHealthChecks(IHealthChecksBuilder builder, IConfiguration configuration) =>
        builder.AddCheck<CronHealthCheck>("cron");

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor("cron-runs-prune", typeof(CronRunsPruneJob), "50 3 * * *",
            "Deletes Cron's run history older than 90 days.");
    }
}
