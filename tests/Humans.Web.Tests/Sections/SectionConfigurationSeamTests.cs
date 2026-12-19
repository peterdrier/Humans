using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Base.Interfaces;
using Humans.Web.Extensions;
using Humans.Web.Extensions.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Web.Tests.Sections;

public class SectionConfigurationSeamTests
{
    /// <summary>Declared by Shell because the host is what reads them.</summary>
    private static readonly string[] HostOwnedKeys =
    [
        "GitHub:Owner", "GitHub:Repository", "GitHub:AccessToken",
        "DevAuth:Enabled", "DevAuth:AllowAdmin",
    ];

    [HumansFact]
    public void Registry_Keys_MatchHostPlusSeam()
    {
        var configuration = new ConfigurationBuilder().Build();

        var fromSeams = new ConfigurationRegistry();
        foreach (var section in SectionDiscoveryExtensions.DiscoverImplementations<ISectionConfiguration>())
        {
            section.DeclareSettings(configuration, fromSeams);
        }

        var composed = new ConfigurationRegistry();
        new ServiceCollection().AddConfigurationMetadata(configuration, composed);

        composed.GetAll().Select(e => e.Key).Should().BeEquivalentTo(
            fromSeams.GetAll().Select(e => e.Key).Concat(HostOwnedKeys));
    }

    /// <summary>A secret nobody can remake with its full scope list is the outage the setup instructions end.</summary>
    [HumansFact]
    public void DeclareSettings_SensitiveSetting_HasSetup()
    {
        AllSettings().Where(e => e.IsSensitive && e.Setup is null).Select(e => e.Key).Should().BeEmpty();
    }

    [HumansFact]
    public void DeclareSettings_Setup_SaysWhatToPick()
    {
        foreach (var setup in AllSettings().Select(e => e.Setup).OfType<CredentialSetup>().Distinct())
        {
            setup.Steps.Should().NotBeEmpty("{0} needs steps", setup.Name);
            (setup.Permissions.Count > 0 || !string.IsNullOrWhiteSpace(setup.PermissionsNote)).Should().BeTrue(
                "{0} lists its permissions or says why there are none", setup.Name);
        }
    }

    /// <summary>The host's and every section's settings, with one mirrored Stripe account that has its own key.</summary>
    private static IReadOnlyList<ConfigurationEntry> AllSettings()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Stripe:MirrorAccounts:0:KeyVariable"] = "STRIPE_SAMPLE_READ_KEY",
            })
            .Build();
        var registry = new ConfigurationRegistry();
        var services = new ServiceCollection();
        services.AddConfigurationMetadata(configuration, registry);
        services.AddAuthentication().AddSignInProviders(configuration, registry);
        return registry.GetAll();
    }

    /// <summary>An empty contribution is a seam implemented and left unfilled.</summary>
    [HumansFact]
    public void Contributions_Each_DeclaresAKey()
    {
        var configuration = new ConfigurationBuilder().Build();
        var contributions = SectionDiscoveryExtensions.DiscoverImplementations<ISectionConfiguration>();

        contributions.Should().NotBeEmpty();

        foreach (var contribution in contributions)
        {
            var registry = new ConfigurationRegistry();
            contribution.DeclareSettings(configuration, registry);
            registry.GetAll().Should().NotBeEmpty(
                "{0} implements the seam", contribution.GetType().FullName);
        }
    }
}
