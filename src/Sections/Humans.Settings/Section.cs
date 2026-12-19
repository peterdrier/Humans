using Humans.Base.Authorization;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Settings.Contracts;
using Humans.Settings.Data;
using Humans.Settings.Jobs;
using Humans.Settings.Services;
using Humans.Settings.ViewComponents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Humans.Audit.Contracts;
using Humans.Settings.Controllers;
using Humans.Base.Models.Tables;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Settings;

public sealed class Section : SectionBase, ISectionAdminNav, ISectionChrome, ISectionSettings, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [EventSettingsStatus.Active] = "bg-success",
            [EventSettingsStatus.Inactive] = "bg-secondary",
            [EventSettingsStatus.Deleted] = "bg-secondary",
        });

        services.AddSingleton<IAuditActionContributor, SettingsAuditActions>();
        // Sentinel stays the pre-rename "system_settings": the history table was renamed too, so an existing database
        // reads an empty history. The sentinel must name a table that exists before this section's pending migrations.
        services.AddSectionDbContext<SettingsDbContext>(sentinelTable: "system_settings");

        services.AddSingleton<ISettingsRepository, Repository>();

        services.AddKeyedScoped<ISettingsWriteService, Service>(CachingSettingsService.InnerServiceKey);
        services.AddSingleton<CachingSettingsService>();
        services.AddSingleton<ISettingsWriteService>(sp => sp.GetRequiredService<CachingSettingsService>());
        services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<CachingSettingsService>());
        services.AddSingleton<IEventSettingsSeeding>(sp => sp.GetRequiredService<CachingSettingsService>());
        services.AddSingleton<IOrgTimeZone>(sp => sp.GetRequiredService<CachingSettingsService>());
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingSettingsService>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<CachingSettingsService>());

        services.AddScoped<RetentionPeriodJob>();
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor("settings-retention-period", typeof(RetentionPeriodJob), "45 3 * * *",
            "Deletes rows older than the retention period on `/Settings` (365 days by default) from five logs: temporary audit entries, camp map history, gate scans, the Google sync log and the Holded call log. Audits each count.");
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<SettingsController>("Event settings", nameof(SettingsController.Index), "fa-solid fa-calendar-days", PolicyNames.AdminOnly, weight: 0),
        ]),
    ];

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.UserMenu, typeof(SettingsUserMenuViewComponent), Weight: 10)];

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("event", "Settings_TabEvent", typeof(EventSettingsTabViewComponent), Weight: int.MinValue),
        new SettingsTab("retention", "Settings_TabRetention", typeof(RetentionSettingsTabViewComponent), PolicyNames.AdminOnly),
    ];
}
