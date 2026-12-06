using AwesomeAssertions;
using Humans.EarlyEntry.Contracts;
using Humans.EarlyEntry.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.EarlyEntry.Tests;

/// <summary>Verifies the orchestrator's scoped registration.</summary>
public class EarlyEntryArchitectureTests
{
    [HumansFact]
    public void Section_RegistersOrchestratorPerRequest()
    {
        // Scoped, so the once-per-request gather never outlives the request and writers
        // in other sections never have to call in here.
        var services = new ServiceCollection();
        new Section().Register(services, new ConfigurationBuilder().Build());

        var registration = services.Should().ContainSingle(d => d.ServiceType == typeof(IEarlyEntryService)).Subject;
        registration.ImplementationType.Should().Be(typeof(EarlyEntryService));
        registration.Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

}
