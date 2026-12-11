using Humans.Base.Demo;
using System.Net.Http.Headers;
using Humans.Base.Authorization;
using Humans.Base.Configuration;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Gdpr.Contracts;
using Humans.MailerLite.Data;
using Humans.MailerLite.Jobs;
using Humans.MailerLite.Services;
using Humans.MailerLite.Services.Audiences;
using Humans.MailerLite.Services.MailerLite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Shifts.Contracts;
using Humans.Users.Contracts;
using Humans.MailerLite.Controllers;

[assembly: NoDemoStory("Vendor mirror: demo people must never reach MailerLite.")]

namespace Humans.MailerLite;

/// <summary>
/// <c>MailerLiteOptions</c> binds here, not in Shell: the section's own client is its only consumer. No caching
/// decorator: the Singleton client holds its own snapshot and refreshes on demand.
/// </summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionConfiguration, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, MailerLiteAuditActions>();
        // The section's only table, so its presence proves the baseline ran.
        services.AddSectionDbContext<MailerLiteDbContext>(sentinelTable: "mailerlite_sync_states");
        services.AddScoped<IMailerLiteRepository, Repository>();

        services
            .Configure<MailerLiteOptions>(configuration.GetSection(MailerLiteOptions.SectionName))
            .Configure<MailerLiteOptions>(opts =>
            {
                // Flat env var for hosts that can't set dotted keys.
                var flat = Environment.GetEnvironmentVariable("MAILERLITE_API_KEY");
                if (!string.IsNullOrWhiteSpace(flat) && string.IsNullOrWhiteSpace(opts.ApiKey))
                    opts.ApiKey = flat;
            });

        // The client is a Singleton so it can cache subscribers and groups across requests.
        services.AddHttpClient(MailerLiteClient.HttpClientName, (sp, http) =>
        {
            var opts = sp.GetRequiredService<IOptions<MailerLiteOptions>>().Value;
            http.BaseAddress = new Uri(opts.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(30);
            if (!AuthenticationHeaderValue.TryParse($"Bearer {opts.ApiKey}", out var authorization)
                || opts.ApiVersion.AsSpan().ContainsAny('\r', '\n'))
                throw new HttpRequestException("MailerLite:ApiKey and MailerLite:ApiVersion must be valid HTTP header values.");
            http.DefaultRequestHeaders.Authorization = authorization;
            http.DefaultRequestHeaders.Add("X-Version", opts.ApiVersion);
            http.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json"));
        });
        services.AddSingleton<IMailerLiteService, MailerLiteClient>();
        services.AddDemoSafetyCheck<MailerLiteDemoSafetyCheck>(configuration);

        // No user-scoped tables, but Article 17 erasure must still delete the MailerLite subscriber.
        services.AddScoped<MailerLiteGdprContributor>();
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<MailerLiteGdprContributor>());

        services.AddScoped<MailerLiteCaller>();
        services.AddScoped<IMailerLiteImportService, MailerLiteImportService>();

        // Audiences are Scoped because their dependencies are.
        services.AddScoped<IMailerLiteAudienceSyncService, MailerLiteAudienceSyncService>();
        services.AddScoped<IMailerLiteAudience, TicketNoShiftsAudience>();
        foreach (var period in new ShiftPeriod?[] { null, ShiftPeriod.Build, ShiftPeriod.Event, ShiftPeriod.Strike })
        {
            services.AddScoped<IMailerLiteAudience>(sp => new HasShiftAudience(
                sp.GetRequiredService<IShiftView>(), sp.GetRequiredService<IUserService>(),
                sp.GetRequiredService<ICommunicationPreferenceService>(), period));
        }
        services.AddScoped<IMailerLiteAudience, HasTicketAudience>();
        services.AddScoped<IMailerLiteAudience, MarketingAudience>();
        services.AddScoped<IMailerLiteAudience, MarketingNoTicketAudience>();

        services.AddTransient<MailerLiteAudienceSyncJob>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<MailerLiteAdminController>("MailerLite", nameof(MailerLiteAdminController.Index), "fa-solid fa-paper-plane", PolicyNames.AdminOnly)
        ])
    ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "MailerLite:ApiKey", "MailerLite", isSensitive: true,
            importance: ConfigurationImportance.Recommended);
        registry.RegisterEnvironmentVariable("MAILERLITE_API_KEY", "MailerLite", isSensitive: true,
            importance: ConfigurationImportance.Recommended);
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        // Opt-in: with MailerLite:AudienceSyncCron unset the job is contributed but not scheduled, and admins
        // sync from /MailerLite/Admin. Set e.g. "0 6 * * *" to enable.
        var configuration = services.GetRequiredService<IConfiguration>();
        var cron = configuration.GetValue<string>("MailerLite:AudienceSyncCron") ?? string.Empty;

        yield return new RecurringJobDescriptor("mailerlite-audience-sync", typeof(MailerLiteAudienceSyncJob), cron,
            "Pushes the MailerLite audiences. Off unless `MailerLite:AudienceSyncCron` is set; *Push now* on `/MailerLite/Admin` runs it by hand.");
    }
}
