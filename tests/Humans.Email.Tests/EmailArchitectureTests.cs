using AwesomeAssertions;
using Humans.Users.Contracts;
using Humans.Email.Data;
using Humans.Email.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Email.Tests;

/// <summary>
/// Email uses the no-decorator variant: outbox reads are sequential queue drains, not a hot
/// request path an in-memory dict would help, and admin dashboard reads are infrequent and small.
/// </summary>
public class EmailArchitectureTests
{
    [HumansFact]
    public void OutboxEmailService_Constructor_TakesNoAddressLookup()
    {
        var ctor = typeof(OutboxEmailService).GetConstructors().Single();
        var paramTypes = ctor.GetParameters().Select(p => p.ParameterType).ToList();

        paramTypes.Should().Contain(typeof(IEmailOutboxRepository),
            because: "outbox writes go through the Email section's repository");
        paramTypes.Should().NotContain(typeof(IUserEmailService),
            because: "every sender passes the recipient's UserId; Email never resolves it from the address (nobodies-collective/Humans#1245)");
    }

    [HumansFact]
    public void OutboxEmailService_TakesConnectorAbstractions()
    {
        var ctor = typeof(OutboxEmailService).GetConstructors().Single();
        var paramTypes = ctor.GetParameters().Select(p => p.ParameterType).ToList();

        paramTypes.Should().Contain(typeof(IEmailBodyComposer),
            because: "branded email wrapping captures IHostEnvironment + EmailSettings; the service takes the abstraction so it stays config-free");
        paramTypes.Should().Contain(typeof(IImmediateOutboxProcessor),
            because: "triggering an immediate outbox run goes through Cron; the service takes the abstraction");
    }

    [HumansFact]
    public void Section_RegistersTheImmediateTrigger()
    {
        var services = new ServiceCollection();
        new Section().Register(services, new ConfigurationBuilder().Build());

        services.Should().ContainSingle(d => d.ServiceType == typeof(IImmediateOutboxProcessor))
            .Which.ImplementationType.Should().Be(typeof(CronImmediateOutboxProcessor));
    }

    [HumansFact]
    public void ConnectorAbstractions_SitOnTheSideTheirImplementationLivesOn()
    {
        // Both are internal because their implementation, registration and consumer all sit in the section.
        typeof(IImmediateOutboxProcessor).Namespace
            .Should().Be("Humans.Email.Services");
        typeof(IImmediateOutboxProcessor).IsPublic.Should().BeFalse();
        typeof(CronImmediateOutboxProcessor).IsPublic.Should().BeFalse();

        typeof(IEmailBodyComposer).Namespace
            .Should().Be("Humans.Email.Services");
        typeof(IEmailBodyComposer).IsPublic.Should().BeFalse();
    }
}
