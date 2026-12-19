using Humans.Audit.Contracts;
using Humans.Base.Enums;
using Humans.Google.Contracts;
using Humans.Google.Data;
using NSubstitute;
using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Google.Health;
using Humans.Google.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Humans.Google.Tests;

public sealed class GoogleCredentiallessProductionTests
{
    [HumansFact]
    public void Registration_InProductionWithoutCredentials_UsesStubSyncService()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [HostDefaults.EnvironmentKey] = Environments.Production,
            })
            .Build();
        var services = new ServiceCollection();

        var act = () => new Section().Register(services, configuration);

        act.Should().NotThrow();
        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IGoogleSyncManagement) &&
            descriptor.ImplementationType == typeof(StubGoogleSyncService));
    }

    [HumansFact]
    public async Task DriveReconciliation_WithoutCredentials_UsesTheExistingNoOpBackend()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new Section().Register(services, new ConfigurationBuilder().Build());
        var outbox = Substitute.For<IGoogleSyncOutboxRepository>();
        var audit = Substitute.For<IAuditLogService>();
        var scheduler = Substitute.For<IGoogleDriveAccessSyncScheduler>();
        services.AddSingleton(outbox);
        services.AddSingleton(audit);
        services.AddSingleton(scheduler);
        services.AddSingleton(Substitute.For<Humans.Base.Authorization.ICurrentUserContext>());
        services.AddSingleton(Substitute.For<Humans.Users.Contracts.IUserService>());
        services.AddSingleton(Substitute.For<Humans.Auth.Contracts.ISystemRoleService>());
        services.AddSingleton(Substitute.For<Humans.Permissions.Contracts.IPermissionService>());
        services.AddSingleton(Substitute.For<Humans.Teams.Contracts.ITeamService>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var drive = scope.ServiceProvider.GetRequiredService<IGoogleDriveSync>();

        drive.Should().BeSameAs(scope.ServiceProvider.GetRequiredService<IGoogleSyncManagement>());
        foreach (var action in new[] { SyncAction.Preview, SyncAction.Execute })
        {
            (await drive.ReconcileAllAsync(action,
                resourceType: GoogleResourceType.DriveFolder, syncSource: GoogleSyncSource.ManualSync)).Diffs.Should().BeEmpty();
            (await drive.ReconcileOneAsync("folder", action))
                .GoogleId.Should().Be("folder");
        }
        outbox.ReceivedCalls().Should().BeEmpty();
        audit.ReceivedCalls().Should().BeEmpty();
        scheduler.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task HealthCheck_WithoutCredentials_IsDegraded()
    {
        var check = new GoogleWorkspaceHealthCheck(
            Options.Create(new GoogleWorkspaceSettings()),
            NullLogger<GoogleWorkspaceHealthCheck>.Instance);

        var result = await check.CheckHealthAsync(
            new HealthCheckContext());

        result.Status.Should().Be(HealthStatus.Degraded);
        result.Description.Should().Be("Google Workspace not configured");
    }
}
