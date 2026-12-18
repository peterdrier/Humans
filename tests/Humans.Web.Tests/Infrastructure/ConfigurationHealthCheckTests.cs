using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Web.Extensions.Infrastructure;
using Humans.Web.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Humans.Web.Tests.Infrastructure;

public sealed class ConfigurationHealthCheckTests
{
    private static readonly Dictionary<string, string?> EmailSettings = new(StringComparer.Ordinal)
    {
        ["Email:SmtpHost"] = "smtp.example.org",
        ["Email:FromAddress"] = "humans@example.org",
        ["Email:BaseUrl"] = "https://humans.example.org",
    };

    [HumansFact]
    public async Task CheckHealthAsync_OnlyOptionalKeysUnset_Healthy()
    {
        var result = await CheckAsync(EmailSettings);

        result.Status.Should().Be(HealthStatus.Healthy);
    }

    [HumansFact]
    public async Task CheckHealthAsync_RequiredKeyUnset_NamesIt()
    {
        var settings = new Dictionary<string, string?>(EmailSettings, StringComparer.Ordinal);
        settings.Remove("Email:SmtpHost");

        var result = await CheckAsync(settings);

        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Data["missingKeys"].Should().BeEquivalentTo(new[] { "Email:SmtpHost" });
    }

    private static Task<HealthCheckResult> CheckAsync(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var registry = new ConfigurationRegistry();
        new ServiceCollection().AddConfigurationMetadata(configuration, registry);

        return new ConfigurationHealthCheck(registry).CheckHealthAsync(new HealthCheckContext());
    }
}
