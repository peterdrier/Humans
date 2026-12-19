using Humans.Base.Configuration;
using Humans.Gdpr.Contracts;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Stripe.Contracts;
using Humans.Stripe.Data;
using Humans.Stripe.Jobs;
using Humans.Stripe.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Stripe.Controllers;
using Humans.Base.Models.Tables;
using Humans.Stripe.Models;

[assembly: Humans.Base.Demo.NoDemoStory("Vendor mirror: its data arrives through the Stripe sync, never from demo stories.")]

namespace Humans.Stripe;

/// <summary>
/// <c>Section</c> (as <c>ISectionConfiguration</c>) declares the same <c>STRIPE_*</c> variables to the settings inventory: rename both
/// together.
/// </summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionConfiguration, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [StripeKeyState.Configured] = "bg-success",
            [StripeKeyState.NotConfigured] = "bg-secondary",
        });

        services.Configure<StripeSettings>(opts =>
        {
            opts.TicketsKey = Environment.GetEnvironmentVariable("STRIPE_TICKETS_KEY") ?? string.Empty;
            opts.StoreKey = Environment.GetEnvironmentVariable("STRIPE_STORE_KEY") ?? string.Empty;
            opts.StoreWebhookSecret = Environment.GetEnvironmentVariable("STRIPE_STORE_WEBHOOK_SECRET") ?? string.Empty;
            opts.WebhookRegistrarKey = Environment.GetEnvironmentVariable("STRIPE_STORE_WEBHOOK_REGISTRAR_KEY") ?? string.Empty;
            opts.WebhookCleanupGitHubOwner = configuration["Stripe:WebhookCleanupOwner"] ?? string.Empty;
            opts.WebhookCleanupGitHubRepository = configuration["Stripe:WebhookCleanupRepository"] ?? string.Empty;
        });
        services.AddScoped<IStripeService, StripeService>();
        services.AddHostedService<StripeStartupSmokeService>();
        services.AddHostedService<StoreWebhookRegistrationService>();

        services.AddSectionDbContext<StripeDbContext>(sentinelTable: "stripe_balance_transactions");
        services.Configure<StripeMirrorOptions>(opts => StripeMirrorConfiguration.Bind(opts,
            configuration.GetSection(StripeMirrorConfiguration.AccountsKey).Get<List<StripeMirrorAccount>>() ?? []));
        services.AddScoped<IStripeMirrorClient, StripeMirrorClient>();
        services.AddScoped<IStripeMirrorRepository, Repository>();
        services.AddScoped<StripeMirrorService>();
        services.AddScoped<IStripeMirrorAdminService>(sp => sp.GetRequiredService<StripeMirrorService>());
        services.AddScoped<IStripeMirrorService>(sp => sp.GetRequiredService<StripeMirrorService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<StripeMirrorService>());
        services.AddScoped<StripeMirrorSyncJob>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<StripeController>("Accounts", nameof(StripeController.Index), "fa-brands fa-stripe-s", FinancePolicies.Read),
            AdminLink<StripeController>("Transactions", nameof(StripeController.Transactions), "fa-solid fa-list", FinancePolicies.Read),
            AdminLink<StripeController>("Payouts", nameof(StripeController.Payouts), "fa-solid fa-building-columns", FinancePolicies.Read),
            AdminLink<StripeController>("Reserves", nameof(StripeController.Reserves), "fa-solid fa-vault", FinancePolicies.Read),
        ]),
    ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor("stripe-mirror-sync", typeof(StripeMirrorSyncJob), "35 3 * * *",
            "Copies the Stripe accounts into the local copy. Read only: Humans never moves money.");
    }

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "Stripe:WebhookCleanupOwner", "Stripe (Store)");
        configuration.GetOptionalSetting(registry, "Stripe:WebhookCleanupRepository", "Stripe (Store)");

        registry.RegisterEnvironmentVariable("STRIPE_TICKETS_KEY", "Stripe (Tickets)", isSensitive: true,
            setup: StripeCredentials.TicketsKey);
        registry.RegisterEnvironmentVariable("STRIPE_STORE_KEY", "Stripe (Store)", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: StripeCredentials.StoreKey);
        registry.RegisterEnvironmentVariable("STRIPE_STORE_WEBHOOK_SECRET", "Stripe (Store)", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: StripeCredentials.StoreWebhookSecret);
        // PR previews only; never set in QA or production.
        registry.RegisterEnvironmentVariable("STRIPE_STORE_WEBHOOK_REGISTRAR_KEY", "Stripe (Store, PR-preview only)",
            isSensitive: true, setup: StripeCredentials.WebhookRegistrarKey);

        // The read-only mirror: the org key for every account without its own key variable.
        registry.RegisterEnvironmentVariable(StripeMirrorConfiguration.OrgKeyVariable, "Stripe (mirror)", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: StripeCredentials.OrgReadKey);
        foreach (var account in configuration.GetSection(StripeMirrorConfiguration.AccountsKey).GetChildren())
        {
            configuration.GetOptionalSetting(registry, $"{account.Path}:Id", "Stripe (mirror)");
            if (configuration.GetOptionalSetting(registry, $"{account.Path}:KeyVariable", "Stripe (mirror)") is { Length: > 0 } variable)
                registry.RegisterEnvironmentVariable(variable, "Stripe (mirror)", isSensitive: true,
                    setup: StripeCredentials.AccountReadKey);
        }
    }
}
