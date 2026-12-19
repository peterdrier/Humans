using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Base.Demo;
using Humans.Base.Hosting;
using Humans.Base.Models.Tables;
using Humans.Development.Controllers;
using Humans.Development.Data;
using Humans.Development.Jobs;
using Humans.Development.Models;
using Humans.Development.Services;
using Humans.Development.Services.Demo;

namespace Humans.Development;

/// <summary>
/// The reference pages work in every environment. Only a known non-Production host registers seed services.
/// <c>Register</c> gets no <see cref="IHostEnvironment"/>, so the name comes from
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
            [FormatOverlap.SameOutput] = "bg-warning text-dark",
            [TranslationState.Complete] = "bg-success",
            [PaletteMemberState.Active] = "bg-success",
            [PaletteMemberState.Pending] = "bg-warning text-dark",
            [PaletteMemberState.Suspended] = "bg-danger",
        });

        if (!IsEnabled(configuration))
        {
            return;
        }

        services.AddScoped<DevelopmentCampRoleSeeder>();
        services.AddScoped<DevPersonaSeeder>();
        services.AddScoped<ContactScrubber>();
        services.AddSingleton<IAuditActionContributor, DevelopmentAuditActions>();

        // The demo ledger's table never exists in Production.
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

    internal static IReadOnlyList<(string Action, string Label, string ResourceKey)> ReferenceTabs { get; } =
    [
        (nameof(DevelopmentController.Index), "Color palette", "Development_ColorPalette"),
        (nameof(DevelopmentController.Components), "Components", "Development_Components"),
        (nameof(DevelopmentController.ScreenRules), "Screen rules", "Development_ScreenRules"),
        (nameof(DevelopmentController.DateFormats), "Date formats", "Development_DateFormats"),
        (nameof(DevelopmentController.Translations), "Translations", "Development_Translations"),
    ];

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            .. ReferenceTabs.Select(tab => AdminLink<DevelopmentController>(
                tab.Label, tab.Action, "fa-solid fa-code", PolicyNames.AdminOnly)),
            AdminLink<DevSeedController>("Seed data", nameof(DevSeedController.Index), "fa-solid fa-seedling", PolicyNames.AdminOnly,
                 environmentGate: env => !env.IsProduction())
                with { IsEnabled = services => services.GetRequiredService<IConfiguration>().GetValue<bool>("DevAuth:Enabled"), },
        ]),
    ];
}
