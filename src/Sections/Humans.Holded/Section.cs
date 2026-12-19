using Humans.Finance.Contracts;
using System.Globalization;
using Humans.Base.Configuration;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Holded.Contracts;
using Humans.Holded.Services;
using Humans.Holded.Data;
using Humans.Holded.Jobs;
using Humans.Holded.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Holded.Controllers;
using Humans.Audit.Contracts;
using Humans.Base.Models.Tables;
using Humans.Holded.Models;

[assembly: Humans.Base.Demo.NoDemoStory("Vendor mirror: its data arrives through the Holded sync, never from demo stories.")]

namespace Humans.Holded;

/// <summary>No GDPR contributor: no table is user-scoped. The member-to-creditor binding is Finance's, and Finance
/// exports it.</summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionConfiguration, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [HoldedConnectionState.NotConfigured] = "bg-secondary",
            [HoldedConnectionState.Configured] = "bg-secondary",
            [HoldedConnectionState.Unreachable] = "bg-warning text-dark",
            [HoldedConnectionState.Connected] = "bg-success",
            [HoldedMirrorState.Agrees] = "bg-success",
        });

        services.AddSingleton<IAuditActionContributor, HoldedAuditActions>();
        // The sentinel must prove this baseline ran. holded_ledger_lines can't: the old root chain and Finance's
        // pre-split model both created it. holded_accounts is created by this baseline alone. Sections migrate in
        // name order, so Finance's drop of its old Holded tables runs before this baseline recreates them.
        services.AddSectionDbContext<HoldedDbContext>(sentinelTable: "holded_accounts");

        // The plan-tier allowance, which no endpoint reports. Left at the default when unset or unparseable.
        services.Configure<HoldedSectionOptions>(opts =>
        {
            if (int.TryParse(configuration["Holded:MonthlyCallBudget"],
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out var budget) && budget > 0)
                opts.MonthlyCallBudget = budget;
        });

        services.Configure<HoldedClientOptions>(opts =>
        {
            // HOLDED_API_KEY_V2, not HOLDED_API_KEY: the v1 API rejects a v2 key, so the names must stay distinct.
            opts.ApiKey = Environment.GetEnvironmentVariable("HOLDED_API_KEY_V2") ?? "";
            opts.BaseUrl = configuration["Holded:BaseUrl"] ?? "https://api.holded.com";
        });

        services.AddSingleton<IHoldedCallLog, HoldedCallLog>();

        services.AddHttpClient<IHoldedClient, HoldedClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        services.AddScoped<IHoldedMirrorRepository, Repository>();
        services.AddScoped<Service>();
        services.AddScoped<IHoldedService>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<IHoldedAdminService>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<IRetentionPeriodContributor>(sp => sp.GetRequiredService<Service>());

        services.AddScoped<IHoldedWrite, HoldedWrite>();
        services.AddExceptionHandler<Infrastructure.HoldedKeyPermissionExceptionHandler>();

        services.AddScoped<IHoldedNightlySync, HoldedNightlySync>();

        services.AddScoped<HoldedSyncJob>();

        services.AddMcpServer().WithTools<HoldedSyncTool>().WithTools<HoldedAccountsTool>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<HoldedController>("Summary", nameof(HoldedController.Index), "fa-solid fa-book", FinancePolicies.Read),
            AdminLink<HoldedController>("Accounts", nameof(HoldedController.Accounts), "fa-solid fa-list-ol", FinancePolicies.Read),
            AdminLink<HoldedController>("Purchases", nameof(HoldedController.Purchases), "fa-solid fa-file-invoice", FinancePolicies.Read),
            AdminLink<HoldedController>("API calls", nameof(HoldedController.Calls), "fa-solid fa-tower-broadcast", FinancePolicies.Read),
        ]),
    ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "Holded:BaseUrl", "Holded");
        configuration.GetOptionalSetting(registry, "Holded:MonthlyCallBudget", "Holded");
        registry.RegisterEnvironmentVariable("HOLDED_API_KEY_V2", "Holded", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: HoldedCredentials.ApiKey);
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "holded-sync", typeof(HoldedSyncJob), "0 3 * * *",
            "Pulls purchase documents and the last 45 days of the ledger from Holded into the local copy, then checks each account adds up.");
    }
}
