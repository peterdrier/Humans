using Humans.Base.Authorization;

namespace Humans.Web.Middleware;

/// <summary>
/// Runs the health endpoints as the system caller: probes hold no cookie, and the checks call section services.
/// </summary>
public sealed class HealthCheckCallerMiddleware(RequestDelegate next, ISystemCallerScope systemCaller)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        using var caller = systemCaller.Enter("HealthCheck");
        await next(context);
    }
}
