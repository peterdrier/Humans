using AwesomeAssertions;
using NSubstitute;
using NodaTime;
using Humans.Users.Contracts;
using Humans.Events.Contracts;
using Humans.Events.Filters;
using Humans.Events.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Events.Tests;

public class EventsArchitectureTests
{
    [HumansFact]
    public void UserMerge_IsForwardedToTheDecorator()
    {
        // The merge fold re-points submitters the approved-event cache serves, so the
        // account-merge fan-out must reach the decorator, not the inner service.
        var services = Registrations();
        services.Should().ContainSingle(d => d.ServiceType == typeof(IUserMerge));

        services.AddLogging();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IUserMerge>()
            .Should().BeSameAs(provider.GetRequiredService<CachingEventService>());
    }

    [HumansFact]
    public void EventsFeatureFilter_RegistersAsScoped()
    {
        var descriptor = Registrations().Single(d => d.ServiceType == typeof(EventsFeatureFilter));

        descriptor.Lifetime.Should().Be(ServiceLifetime.Scoped,
            because: "MVC action filters resolve per-request; a Singleton filter would capture per-request state");
    }

    /// <summary>The section's own DI registrations, from <see cref="Section.Register"/>.</summary>
    private static ServiceCollection Registrations()
    {
        var services = new ServiceCollection();
        new Section().Register(services, new ConfigurationBuilder().Build());
        return services;
    }

    /// <summary>
    /// <see cref="IEventManagement"/> and <see cref="IEventService"/> resolve to one singleton from the production <c>Section.Register</c>, not a test-built mirror of it.
    /// </summary>
    [HumansFact]
    public void EventInterfaces_Resolved_AreSameInstance()
    {
        var services = Registrations();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IClock>());

        using var provider = services.BuildServiceProvider();

        var fromManagement = provider.GetRequiredService<IEventManagement>();
        var fromPublic = provider.GetRequiredService<IEventService>();

        fromManagement.Should().BeOfType<CachingEventService>(
            because: "the cache decorator is the section's public face");
        ReferenceEquals(fromManagement, fromPublic).Should().BeTrue(
            because: "both interfaces must expose the same singleton so the cache is shared");
    }
}
