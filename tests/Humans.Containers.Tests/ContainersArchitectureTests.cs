using AwesomeAssertions;
using Humans.Containers.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Containers.Tests;

public class ContainersArchitectureTests
{
    [HumansFact]
    public void AuditSubjectTypes_AreLiterals_NotNameof()
    {
        // These are literal string values we store in the DB. Pinned so a rename can't
        // quietly change them and orphan existing audit_log rows
        // (memory/code/type-name-as-persisted-string.md).
        ContainersAuditSubjectTypes.Container.Should().Be("Container");
        ContainersAuditSubjectTypes.ContainerPlacement.Should().Be("ContainerPlacement");
        ContainersAuditSubjectTypes.Camp.Should().Be("Camp");
    }

    [HumansFact]
    public void Section_RegistersItsOwnAuthorizationHandler()
    {
        // Every container permission check runs through this handler. Drop the
        // registration and each one fails, so every container page returns 403 —
        // with the whole suite still green, because no test drives those URLs and
        // the handler's own tests build it by hand.
        Registrations().Should().ContainSingle(d =>
            d.ServiceType == typeof(IAuthorizationHandler)
            && d.ImplementationType!.Name == "ContainerAuthorizationHandler");
    }

    /// <summary>The section's own DI registrations, from <see cref="Section.Register"/>.</summary>
    private static ServiceCollection Registrations()
    {
        var services = new ServiceCollection();
        new Section().Register(services, new ConfigurationBuilder().Build());
        return services;
    }

}
