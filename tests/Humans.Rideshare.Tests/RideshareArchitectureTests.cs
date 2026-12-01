using Humans.Rideshare.Contracts;
using AwesomeAssertions;
using Humans.Gdpr.Contracts;
using Humans.Rideshare.Data;
using Humans.Rideshare.Services;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Rideshare.Tests;

/// <summary>
/// Architecture tests pinning the Rideshare section's DI shape: Singleton repository over
/// the context factory, the keyed inner service behind a Singleton caching decorator, the
/// GDPR contributor forwarded to that decorator.
/// </summary>
public class RideshareArchitectureTests
{
    [HumansFact]
    public void Repository_IsASingletonOverTheContextFactory()
    {
        var descriptor = Registrations().Single(d => d.ServiceType == typeof(IRideshareRepository));

        descriptor.Lifetime.Should().Be(ServiceLifetime.Singleton,
            because: "the repository opens its own short-lived context per call through IDbContextFactory");
        descriptor.ImplementationType.Should().Be(typeof(RideshareRepository));
    }

    [HumansFact]
    public void InnerService_IsKeyedScoped_UnderTheDecoratorsKey()
    {
        var descriptor = Registrations().Single(d =>
            d.ServiceType == typeof(IRideshareService) && d.IsKeyedService);

        descriptor.ServiceKey.Should().Be(CachingRideshareService.InnerServiceKey);
        descriptor.Lifetime.Should().Be(ServiceLifetime.Scoped);
        descriptor.KeyedImplementationType.Should().Be(typeof(RideshareService));
    }

    [HumansFact]
    public void Decorator_Registration_IsSingletonService()
    {
        var services = Registrations();
        services.Single(d => d.ServiceType == typeof(CachingRideshareService)).Lifetime
            .Should().Be(ServiceLifetime.Singleton, because: "the snapshot cache lives on the instance");
        services.Single(d => d.ServiceType == typeof(IRideshareService) && !d.IsKeyedService).Lifetime
            .Should().Be(ServiceLifetime.Singleton);

        services.AddLogging();
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IRideshareService>()
            .Should().BeOfType<CachingRideshareService>()
            .And.BeSameAs(provider.GetRequiredService<CachingRideshareService>());
    }

    [HumansFact]
    public void UserDataContributor_IsForwardedToTheDecorator()
    {
        // Erasure empties rows the cache serves, so the GDPR fan-out must reach the
        // decorator — drop this forwarder and export/erasure silently skip Rideshare.
        var services = Registrations();
        services.Should().ContainSingle(d => d.ServiceType == typeof(IUserDataContributor));

        services.AddLogging();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IUserDataContributor>()
            .Should().BeSameAs(provider.GetRequiredService<CachingRideshareService>());
    }

    [HumansFact]
    public void UserMerge_IsForwardedToTheDecorator()
    {
        // The merge fold re-points rows the snapshot cache serves, so the account-merge
        // fan-out must reach the decorator — drop this forwarder and a merged member's
        // trips, requests and interests silently stay on the archived account.
        var services = Registrations();
        services.Should().ContainSingle(d => d.ServiceType == typeof(IUserMerge));

        services.AddLogging();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IUserMerge>()
            .Should().BeSameAs(provider.GetRequiredService<CachingRideshareService>());
    }

    /// <summary>The section's own DI registrations, from <see cref="Section.Register"/>.</summary>
    private static ServiceCollection Registrations()
    {
        var services = new ServiceCollection();
        new Section().Register(services, new ConfigurationBuilder().Build());
        return services;
    }

}
