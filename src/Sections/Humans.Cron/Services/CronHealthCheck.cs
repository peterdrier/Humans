using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Humans.Cron.Services;

/// <summary>Unhealthy when the scheduler should be running and its loop has stopped: no job would run on time.</summary>
internal sealed class CronHealthCheck(IServiceProvider services) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (services.GetService<CronScheduler>() is not { } scheduler)
            return Task.FromResult(HealthCheckResult.Healthy("The scheduler is switched off on this host"));

        return Task.FromResult(scheduler.ExecuteTask is { IsCompleted: false }
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The cron scheduler is not running"));
    }
}
