using AwesomeAssertions;
using Humans.Web.Middleware;
using Microsoft.AspNetCore.Http;

namespace Humans.Web.Tests.Middleware;

public sealed class HealthCheckCallerMiddlewareTests
{
    private readonly TestCallerContext _caller = new(new HttpContextAccessor());

    private async Task<string?> SystemNameSeenAtAsync(string path)
    {
        string? seen = null;
        var middleware = new HealthCheckCallerMiddleware(_ =>
        {
            seen = _caller.SystemName;
            return Task.CompletedTask;
        }, _caller);

        await middleware.InvokeAsync(new DefaultHttpContext { Request = { Path = path } });
        return seen;
    }

    [HumansFact]
    public async Task InvokeAsync_HealthPath_RunsAsSystem()
    {
        (await SystemNameSeenAtAsync("/health/ready")).Should().Be("HealthCheck");
        _caller.SystemName.Should().BeNull();
    }

    [HumansFact]
    public async Task InvokeAsync_OtherPath_LeavesCallerAlone() =>
        (await SystemNameSeenAtAsync("/healthy-recipes")).Should().BeNull();
}
