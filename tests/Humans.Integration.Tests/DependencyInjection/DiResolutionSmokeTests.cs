using System.Text;
using Humans.Base.Interfaces;
using Humans.Email.Services;
using Humans.Integration.Tests.Infrastructure;
using Humans.Web.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Humans.Integration.Tests.DependencyInjection;

public class DiResolutionSmokeTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private static readonly HashSet<Type> RuntimeBootstrappedServiceTypes =
    [
        typeof(IImmediateOutboxProcessor),
    ];

    [HumansFact(Timeout = 60000)]
    public async Task Registrations_AppScope_AllResolve()
    {
        await using var scope = Factory.Services.CreateAsyncScope();

        var failures = new List<string>();

        foreach (var group in Factory.RegisteredServices
                     .Where(IsResolvableApplicationRegistration)
                     .GroupBy(d => d.ServiceType)
                     .OrderBy(g => g.Key.FullName, StringComparer.Ordinal))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (group.Count() == 1)
                {
                    // GetRequiredService throws if the service is missing; no null path.
                    scope.ServiceProvider.GetRequiredService(group.Key);
                }
                else
                {
                    var enumerableType = typeof(IEnumerable<>).MakeGenericType(group.Key);
                    var resolved = scope.ServiceProvider.GetRequiredService(enumerableType);
                    if (resolved is not System.Collections.ICollection collection || collection.Count < group.Count())
                    {
                        failures.Add(
                            $"{group.Key.FullName}: expected at least {group.Count()} registrations from IEnumerable<{group.Key.Name}>");
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{group.Key.FullName}: {ex.GetType().Name} - {ex.Message}");
            }
        }

        if (failures.Count > 0)
        {
            var message = new StringBuilder()
                .AppendLine("The following app registrations failed DI resolution:")
                .AppendJoin(Environment.NewLine, failures)
                .ToString();
            Assert.Fail(message);
        }
    }

    /// <summary>
    /// The converse of the test above: every recurring job sections contribute through <c>ISectionJobs</c> can be built
    /// when Cron asks. A scheduled but unregistered job throws on every tick and silently never runs, and that has
    /// shipped before.
    /// </summary>
    [HumansFact(Timeout = 60000)]
    public async Task RecurringJobs_AppScope_AllResolve()
    {
        var contributedJobs = SectionDiscoveryExtensions.DiscoverImplementations<ISectionJobs>()
            .SelectMany(contributor => contributor.Jobs(Factory.Services)).ToList();

        Assert.NotEmpty(contributedJobs);

        // Two jobs sharing an id would mean one schedule quietly overwriting the other.
        Assert.Empty(contributedJobs
            .GroupBy(job => job.Id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key));

        await using var scope = Factory.Services.CreateAsyncScope();

        var failures = new List<string>();

        foreach (var job in contributedJobs)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                scope.ServiceProvider.GetRequiredService(job.JobType);
            }
            catch (Exception ex)
            {
                failures.Add($"{job.Id} ({job.JobType.FullName}): {ex.GetType().Name} - {ex.Message}");
            }
        }

        if (failures.Count > 0)
        {
            var message = new StringBuilder()
                .AppendLine("These recurring jobs are scheduled but cannot be built from the container:")
                .AppendJoin(Environment.NewLine, failures)
                .ToString();
            Assert.Fail(message);
        }
    }

    private static bool IsResolvableApplicationRegistration(ServiceDescriptor descriptor)
    {
        if (descriptor.IsKeyedService)
            return false;

        var serviceType = descriptor.ServiceType;
        if (RuntimeBootstrappedServiceTypes.Contains(serviceType))
            return false;

        if (serviceType.IsGenericTypeDefinition)
            return false;

        if (serviceType.IsConstructedGenericType &&
            serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return false;

        var serviceNamespace = serviceType.Namespace ?? string.Empty;
        var implementationNamespace = descriptor.ImplementationType?.Namespace ?? string.Empty;

        var isOurService =
            serviceNamespace.StartsWith("Humans.", StringComparison.Ordinal) ||
            implementationNamespace.StartsWith("Humans.", StringComparison.Ordinal);

        if (!isOurService)
            return false;

        return serviceType != typeof(Program);
    }
}
