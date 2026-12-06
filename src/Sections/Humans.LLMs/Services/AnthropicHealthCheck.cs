using Humans.LLMs.Services.Anthropic;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Humans.LLMs.Services;

/// <summary>
/// Unhealthy while Anthropic refuses calls for billing: it has no balance endpoint, so a refused call is the only
/// warning. Otherwise DNS reachability only, and healthy without probing when no API key is set.
/// </summary>
internal sealed class AnthropicHealthCheck(IOptions<AnthropicOptions> options, ILLMsCallLogService log) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.Value.ApiKey))
            return HealthCheckResult.Healthy("no API key configured");

        if (await log.IsOutOfCreditAsync(cancellationToken))
            return HealthCheckResult.Unhealthy("Anthropic refused the latest call: out of credit");

        try
        {
            _ = await System.Net.Dns.GetHostAddressesAsync("api.anthropic.com", cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Degraded("DNS failed", ex);
        }
    }
}
