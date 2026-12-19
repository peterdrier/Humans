using Humans.Base.Configuration;
using Humans.Base.Interfaces;
using Humans.Pretix.Services;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Pretix;

/// <summary>
/// The pretix ticketing platform. Bound in every environment, live whenever configured: pretix runs a test mode of its
/// own, and QA needs a real instance to try the option against. Unconfigured, <c>IsConfigured</c> is false and
/// Tickets takes no orders on it.
/// </summary>
public sealed class Section : SectionBase, ISectionConfiguration, ISectionAdminNav
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PretixSettings>(opts =>
        {
            configuration.GetSection(PretixSettings.SectionName).Bind(opts);
            opts.ApiToken = Environment.GetEnvironmentVariable("PRETIX_API_TOKEN") ?? opts.ApiToken;
            opts.WebhookSecret = Environment.GetEnvironmentVariable("PRETIX_WEBHOOK_SECRET") ?? opts.WebhookSecret;
        });

        services.AddHttpClient<PretixPlatform>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<ITicketingPlatform>(sp => sp.GetRequiredService<PretixPlatform>());
    }

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "Pretix:BaseUrl", "Pretix");
        configuration.GetOptionalSetting(registry, "Pretix:Organizer", "Pretix");
        registry.RegisterEnvironmentVariable("PRETIX_API_TOKEN", "Pretix", isSensitive: true,
            setup: PretixCredentials.ApiToken);
        registry.RegisterEnvironmentVariable("PRETIX_WEBHOOK_SECRET", "Pretix", isSensitive: true,
            setup: PretixCredentials.WebhookSecret);
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
        [TicketsPlatformAdminNav.Group("pretix", PretixPlatform.PlatformKey, "fa-solid fa-store")];
}
