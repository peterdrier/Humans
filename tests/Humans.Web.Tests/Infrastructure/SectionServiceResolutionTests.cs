using AwesomeAssertions;
using Hangfire;
using Hangfire.InMemory;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Humans.Web.Tests.Infrastructure;

/// <summary>
/// Resolves every Humans service the real <c>Program.cs</c> host registers, in a scope. Building the host runs
/// ValidateOnBuild and ValidateScopes (captive dependencies); resolving runs the
/// <c>sp =&gt; sp.GetRequiredService&lt;T&gt;()</c> forwarding factories those can't see into, so a constructor
/// cycle fails here instead of hanging at the first request. Nothing opens the database.
/// </summary>
public sealed class SectionServiceResolutionTests
{
    [HumansFact]
    public async Task RegisteredServices_Each_Resolves()
    {
        await using var factory = new NoDatabaseFactory();
        var provider = factory.Services;
        var current = "(none)";
        var failures = new List<string>();
        var worker = new Thread(() =>
            {
                using var scope = provider.CreateScope();
                foreach (var d in factory.Registrations.Where(IsHumansService))
                {
                    current = Describe(d);
                    try
                    {
                        _ = d.IsKeyedService
                            ? scope.ServiceProvider.GetRequiredKeyedService(d.ServiceType, d.ServiceKey)
                            : scope.ServiceProvider.GetRequiredService(d.ServiceType);
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{current}: {ex.GetBaseException().Message}");
                    }
                }
                current = null!;
            })
        { IsBackground = true };
        worker.Start();

        // Under HumansFact's 30s timeout, which would otherwise fail first without naming the service.
        worker.Join(TimeSpan.FromSeconds(25)).Should().BeTrue(
            because: $"resolution hung on {current}, which means a constructor cycle");
        failures.Should().BeEmpty();
    }

    private static bool IsHumansService(ServiceDescriptor d) =>
        !d.ServiceType.IsGenericTypeDefinition
        && (IsHumans(d.ServiceType)
            || IsHumans(d.IsKeyedService ? d.KeyedImplementationType : d.ImplementationType));

    private static bool IsHumans(Type? t) => t?.Assembly.GetName().Name?.StartsWith("Humans.", StringComparison.Ordinal) == true;

    private static string Describe(ServiceDescriptor d) => d.IsKeyedService ? $"{d.ServiceType.FullName} [{d.ServiceKey}]" : d.ServiceType.FullName!;
}

/// <summary>Boots the real app without a database or background jobs; HTTP smoke tests and service-resolution checks share it.</summary>
public sealed class NoDatabaseFactory : WebApplicationFactory<Program>
{
    /// <summary>Every registration the host was built from, captured after the test overrides.</summary>
    public IReadOnlyList<ServiceDescriptor> Registrations { get; private set; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // The connection string is never opened: job storage is in memory and hosted services are removed.
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection",
            "Host=localhost;Database=stub;Username=stub;Password=stub");
        builder.UseSetting("Email:SmtpHost", "localhost");
        builder.UseSetting("Email:FromAddress", "test@example.com");
        builder.UseSetting("Email:BaseUrl", "https://localhost");
        builder.UseSetting("GoogleMaps:ApiKey", "stub");
        // The Google sign-in handler validates its options on the first request through the pipeline.
        builder.UseSetting("Authentication:Google:ClientId", "stub");
        builder.UseSetting("Authentication:Google:ClientSecret", "stub");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<JobStorage>();
            services.AddSingleton<JobStorage>(new InMemoryStorage());
            services.AddSingleton(Substitute.For<IBackgroundJobClient>());
            // Key storage is the system DbContext; antiforgery and auth cookies need a provider that works without it.
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            Registrations = services.ToList();
        });
    }
}
