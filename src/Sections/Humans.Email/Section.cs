using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Humans.Base.Authorization;
using Humans.Base.Configuration;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Email.Contracts;
using Humans.Email.Controllers;
using Humans.Email.Data;
using Humans.Email.Health;
using Humans.Email.Jobs;
using Humans.Email.Services;
using Humans.Email.ViewComponents;
using Humans.Gdpr.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Humans.Audit.Contracts;
using Humans.Base.Models;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;

[assembly: Humans.Base.Demo.NoDemoStory("Crosscut: filled by the actions other sections' stories take.")]

namespace Humans.Email;

/// <summary><c>EmailSettings</c> is bound in Shell, not here: many sections read it.</summary>
public sealed class Section :
    SectionBase,
    ISectionAccessMatrix,
    ISectionAdminNav,
    ISectionAdminTiles,
    ISectionChrome,
    ISectionConfiguration,
    ISectionHealthChecks,
    ISectionJobs,
    ISectionSettings,
    IUserPart
{
    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "EmailOutbox",
            SectionName = "Email Outbox",
            Order = 94,
            Roles = ["Admin"],
            Features =
            [
                Of("Email outbox", ("Admin", Allowed)),
            ],
        },
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, EmailAuditActions>();
        services.AddSectionDbContext<EmailDbContext>(sentinelTable: "email_outbox_messages");

        services.AddSingleton<IEmailOutboxRepository, EmailOutboxRepository>();

        // Missing SMTP must not block boot or silently discard production mail through the
        // stub. Resolve the environment here; Section.Register has no environment argument.
        var hasSmtpHost = !string.IsNullOrWhiteSpace(configuration["Email:SmtpHost"]);
        services.AddScoped<IEmailTransport>(sp =>
            hasSmtpHost || sp.GetRequiredService<IHostEnvironment>().IsProduction()
                ? ActivatorUtilities.CreateInstance<SmtpEmailTransport>(sp)
                : ActivatorUtilities.CreateInstance<StubEmailTransport>(sp));

        services.AddSingleton<IEmailBodyComposer, BrandedEmailBodyComposer>();
        services.AddScoped<EmailPreviewService>();
        services.AddScoped<IEmailPreviewService>(sp => sp.GetRequiredService<EmailPreviewService>());
        services.AddScoped<IEmailPreviewManagement>(sp => sp.GetRequiredService<EmailPreviewService>());
        services.AddScoped<IEmailMessageFactory, EmailMessageFactory>();
        services.AddScoped<IEmailPreviewContributor, FacilitatedMessagePreviews>();
        services.AddScoped<IEmailService, OutboxEmailService>();
        services.AddScoped<IImmediateOutboxProcessor, CronImmediateOutboxProcessor>();
        services.AddScoped<ComposerSelfSendService>();

        // The composer's "Send to me" is an open, authenticated send: cap it per member on top of the
        // Shell's global limiter.
        services.Configure<RateLimiterOptions>(options => options.AddPolicy(
            EmailPreviewController.SelfSendRateLimitPolicy,
            context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = EmailPreviewController.SelfSendPermitsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    AutoReplenishment = true,
                })));

        services.AddScoped<EmailOutboxService>();
        services.AddScoped<IEmailOutboxManagement>(sp => sp.GetRequiredService<EmailOutboxService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<EmailOutboxService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<EmailOutboxService>());

        services.AddSingleton<ICommunicationPreferenceRepository, CommunicationPreferenceRepository>();
        services.AddScoped<IUnsubscribeTokenProvider, UnsubscribeTokenProvider>();
        services.AddScoped<CommunicationPreferenceService>();
        services.AddScoped<ICommunicationPreferenceManagement>(sp => sp.GetRequiredService<CommunicationPreferenceService>());
        services.AddScoped<ICommunicationPreferenceService>(sp => sp.GetRequiredService<CommunicationPreferenceService>());
        services.AddScoped<ICommunicationPreferenceWrite>(sp => sp.GetRequiredService<CommunicationPreferenceService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CommunicationPreferenceService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CommunicationPreferenceService>());
        services.AddScoped<IUnsubscribeService, UnsubscribeService>();

        services.AddScoped<IEmailOutboxProcessor, EmailOutboxProcessor>();

        services.AddScoped<ProcessEmailOutboxJob>();
        services.AddScoped<CleanupEmailOutboxJob>();
    }

    private static readonly AdminNavItem OutboxLink =
        AdminLink<EmailController>("Outbox", nameof(EmailController.EmailOutbox), "fa-solid fa-inbox", PolicyNames.AdminOnly, weight: 10);

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<EmailController>("Preview", nameof(EmailController.EmailPreview), "fa-solid fa-envelope", PolicyNames.AdminOnly, weight: 0),
            OutboxLink,
        ]),
    ];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new("email.outbox", "Email", OutboxAsync, PolicyNames.AdminOnly, Weight: 50) { Tools = [OutboxLink] },
    ];

    private static async ValueTask<AdminTileValue?> OutboxAsync(IServiceProvider sp, CancellationToken ct)
    {
        // recentMessageCount: 0 — the tile wants the count, not the messages.
        var stats = await sp.GetRequiredService<IEmailOutboxManagement>().GetOutboxStatsAsync(0, ct);
        var state = stats.IsPaused ? "sending paused" : string.Create(CultureInfo.CurrentCulture, $"{stats.QueuedCount:N0} queued");
        return new AdminTileValue(stats.SentLast24HoursCount.ToString("N0", CultureInfo.CurrentCulture),
            Detail: "sent in 24h", Severity: stats.IsPaused ? TileSeverity.Warning : TileSeverity.Normal, Secondary: state);
    }

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [
            new(ChromeSlots.WidgetGallery, typeof(EmailGalleryViewComponent)),
            new("community-activity", typeof(CommunityEmailActivityViewComponent)),
        ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetRequiredSetting(registry, "Email:SmtpHost", "Email");
        configuration.GetOptionalSetting(registry, "Email:Username", "Email", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: EmailCredentials.SmtpRelay);
        configuration.GetOptionalSetting(registry, "Email:Password", "Email", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: EmailCredentials.SmtpRelay);
        configuration.GetRequiredSetting(registry, "Email:FromAddress", "Email");
        configuration.GetRequiredSetting(registry, "Email:BaseUrl", "Email");
        configuration.GetOptionalSetting(registry, "Email:DpoAddress", "Email",
            importance: ConfigurationImportance.Recommended);
    }

    void ISectionHealthChecks.AddHealthChecks(IHealthChecksBuilder builder, IConfiguration configuration)
    {
        builder.AddCheck<SmtpHealthCheck>("smtp", tags: [HealthCheckTags.External]);
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "email-outbox-process", typeof(ProcessEmailOutboxJob), "*/1 * * * *",
            "Sends the emails waiting in the outbox.");

        yield return new RecurringJobDescriptor(
            "email-outbox-cleanup", typeof(CleanupEmailOutboxJob), "15 2 * * 0",
            "Deletes stored copies of sent emails older than 120 days.");
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("email", "Settings_TabEmail", typeof(EmailPauseSettingsTabViewComponent), PolicyNames.AdminOnly),
    ];

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.AdminDetail, typeof(OutboxCardViewComponent), Weight: 200),
        new(UserPartSlots.AdminDetail, typeof(CommunicationPreferencesCardViewComponent), Weight: 210),
    ];
}
