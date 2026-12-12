using Humans.Base.Authorization;
using Humans.Base.Models.Tables;
using Humans.Development.Models;
using Humans.Base.Interfaces;
using Humans.Base.Demo;
using Humans.Base.Hosting;
using Humans.Development.Data;
using Humans.Development.Jobs;
using Humans.Development.Services;
using Humans.Development.Services.Demo;
using Humans.Development.Controllers;

namespace Humans.Development;

/// <summary>
/// Registers the dev seeders outside Production only, and fails closed: an environment name it cannot read registers
/// nothing. <c>Register</c> gets no <see cref="IHostEnvironment"/>, so the name comes from
/// <see cref="HostDefaults.EnvironmentKey"/> in configuration.
/// </summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [RuleVerdict.Do] = "bg-success",
            [RuleVerdict.Dont] = "bg-danger",
        });

        if (!IsEnabled(configuration))
        {
            return;
        }

        services.AddScoped<DevelopmentCampRoleSeeder>();
        services.AddScoped<DevPersonaSeeder>();

        // Outside Production only, like everything above: the demo ledger's table never exists there.
        services.AddSectionDbContext<DevelopmentDbContext>(sentinelTable: "demo_ledger");
        services.AddSingleton<IDemoLedgerRepository, DemoLedgerRepository>();
        services.AddSingleton<DemoRunStatus>();
        services.AddScoped<DemoWorldRunner>();
        services.AddScoped<DemoWorldJob>();
        services.AddDemoStory<DemoCastStory>(configuration);
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        if (!IsEnabled(services.GetRequiredService<IConfiguration>()))
            yield break;

        yield return new RecurringJobDescriptor(
            DemoWorldJob.JobId, typeof(DemoWorldJob), "",
            "Builds, tops up or resets the demo world, when an admin presses the button on the seed page.");
    }

    private static bool IsEnabled(IConfiguration configuration)
    {
        var environmentName = configuration[HostDefaults.EnvironmentKey];
        return !string.IsNullOrWhiteSpace(environmentName)
            && !string.Equals(environmentName, Environments.Production, StringComparison.OrdinalIgnoreCase);
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<DevSeedController>("Seed data", nameof(DevSeedController.Index), "fa-solid fa-seedling", PolicyNames.AdminOnly,
                 environmentGate: env => !env.IsProduction())
        ])
    ];
}
