using AwesomeAssertions;
using Humans.Base.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Humans.Development.Tests;

public class DevelopmentArchitectureTests
{
    [HumansTheory]
    [Xunit.InlineData("Production", true)]
    [Xunit.InlineData("Staging", false)]
    public void Groups_SeedingDisabled_KeepReferenceTabs(string environment, bool devAuthEnabled)
    {
        var host = Substitute.For<IWebHostEnvironment>();
        host.EnvironmentName.Returns(environment);
        var config = new ConfigurationManager { ["DevAuth:Enabled"] = devAuthEnabled.ToString() };
        using var services = new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        ISectionAdminNav navigation = new Section();

        var visible = navigation.Groups().Single().Items
            .Where(item => (item.EnvironmentGate?.Invoke(host) ?? true) && (item.IsEnabled?.Invoke(services) ?? true));

        visible.Select(item => item.Action).Should().Equal(Section.ReferenceTabs.Select(tab => tab.Action));
    }

    [HumansFact]
    public void Register_ProductionOrUnknownEnvironment_BindsNothing()
    {
        // Register() must skip the seeders, which create real login accounts, outside a dev
        // environment — when in doubt, register nothing. Only this can check it: the test host
        // always runs as "Testing", where the seeders DO get registered.
        Register(Environments.Production).Should().BeEmpty();
        Register("PRODUCTION").Should().BeEmpty();
        Register(environmentName: null).Should().BeEmpty();
        Register(environmentName: "   ").Should().BeEmpty();
    }

    private static IServiceCollection Register(string? environmentName)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [HostDefaults.EnvironmentKey] = environmentName,
            })
            .Build();

        var services = new ServiceCollection();
        new Section().Register(services, configuration);
        return services;
    }
}
