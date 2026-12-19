using Humans.Base.Configuration;
using Humans.Base.Interfaces;

namespace Humans.Web.Extensions.Infrastructure;

/// <summary>
/// Fills the <see cref="ConfigurationRegistry"/> the admin Configuration page reads. Shell
/// declares only the keys the host itself reads; every other key is declared by the section
/// that reads it, through <see cref="ISectionConfiguration"/>, and iterated here.
/// </summary>
internal static class ConfigurationMetadataExtensions
{
    internal static IServiceCollection AddConfigurationMetadata(
        this IServiceCollection services,
        IConfiguration configuration,
        ConfigurationRegistry? configRegistry)
    {
        if (configRegistry is not null)
        {
            // Host-owned. GitHub:* binds GitHubSettings in Shell's telemetry infrastructure and
            // four sections read it through that binding, so no one section owns the keys.
            // Recommended, not required: Owner and Repository default to the Nobodies legal repo, and
            // a public repo syncs without a token, so a missing key must not fail /health/ready.
            configuration.GetOptionalSetting(configRegistry, "GitHub:Owner", "GitHub",
                importance: ConfigurationImportance.Recommended);
            configuration.GetOptionalSetting(configRegistry, "GitHub:Repository", "GitHub",
                importance: ConfigurationImportance.Recommended);
            configuration.GetOptionalSetting(configRegistry, "GitHub:AccessToken", "GitHub",
                isSensitive: true, importance: ConfigurationImportance.Recommended, setup: HostCredentials.GitHubToken);

            // Host-owned: Shell's own Account/Login view reads DevAuth:Enabled.
            configuration.GetOptionalSetting(configRegistry, "DevAuth:Enabled", "Development");
            // Per-PR previews only, set by docker-entrypoint.sh; QA leaves it off.
            configuration.GetOptionalSetting(configRegistry, "DevAuth:AllowAdmin", "Development");

            foreach (var section in SectionDiscoveryExtensions.DiscoverImplementations<ISectionConfiguration>())
            {
                section.DeclareSettings(configuration, configRegistry);
            }
        }

        return services;
    }
}
