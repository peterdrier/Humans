using Humans.Audit.Contracts;
using Humans.Base.Configuration;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Pleo.Contracts;
using Humans.Pleo.Data;
using Humans.Pleo.Jobs;
using Humans.Pleo.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Pleo.Controllers;
using Humans.Base.Models.Tables;
using Humans.Pleo.Models;

[assembly: Humans.Base.Demo.NoDemoStory("Vendor mirror: its data arrives through the Pleo sync, never from demo stories.")]

namespace Humans.Pleo;

/// <summary>No GDPR contributor: cardholders are mirrored by Pleo id, name and code only, bound to no member, and a sweep
/// drops anyone Pleo no longer returns.</summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionConfiguration, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [PleoKeyState.Configured] = "bg-success",
            [PleoKeyState.NotConfigured] = "bg-secondary",
        });

        services.AddSectionDbContext<PleoDbContext>(sentinelTable: "pleo_entries");

        services.Configure<PleoClientOptions>(opts =>
        {
            opts.ApiKey = Environment.GetEnvironmentVariable("PLEO_API_KEY") ?? "";
            opts.CompanyId = Environment.GetEnvironmentVariable("PLEO_COMPANY_ID") ?? "";
            opts.BaseUrl = configuration["Pleo:BaseUrl"] ?? "https://external.pleo.io";
        });

        services.AddHttpClient<IPleoClient, PleoClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        services.AddScoped<IPleoRepository, Repository>();
        services.AddScoped<Service>();
        services.AddScoped<IPleoService>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<IPleoAdminService>(sp => sp.GetRequiredService<Service>());

        services.AddScoped<PleoSyncJob>();

        services.AddSingleton<IAuditActionContributor, PleoAuditActions>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<PleoController>("Summary", nameof(PleoController.Index), "fa-solid fa-credit-card", FinancePolicies.Read),
            AdminLink<PleoController>("Entries", nameof(PleoController.Entries), "fa-solid fa-list", FinancePolicies.Read),
            AdminLink<PleoController>("Categories", nameof(PleoController.Categories), "fa-solid fa-tags", FinancePolicies.Read),
        ]),
    ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "Pleo:BaseUrl", "Pleo");
        registry.RegisterEnvironmentVariable("PLEO_API_KEY", "Pleo", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: PleoCredentials.ApiKey);
        registry.RegisterEnvironmentVariable("PLEO_COMPANY_ID", "Pleo", isSensitive: false,
            importance: ConfigurationImportance.Recommended, setup: PleoCredentials.ApiKey);
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor("pleo-sync", typeof(PleoSyncJob), "15 3 * * *",
            "Copies Pleo card spending, the chart of accounts, categories, cardholders and the wallet balance into the local copy.");
    }
}
