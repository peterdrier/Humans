using AwesomeAssertions;
using Humans.Web.Middleware;
using Microsoft.AspNetCore.Http;

namespace Humans.Web.Tests.Middleware;

public sealed class CspNonceMiddlewareTests
{
    [HumansFact]
    public async Task ReExecutedRequest_Csp_UsesRenderedNonce()
    {
        // UseStatusCodePagesWithReExecute runs the pipeline again on the same response for a 404/403 page.
        var context = new DefaultHttpContext();
        var middleware = new CspNonceMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(context);
        await middleware.InvokeAsync(context);

        var csp = context.Response.Headers.ContentSecurityPolicy;
        csp.Count.Should().Be(1);
        csp.ToString().Should().Contain($"'nonce-{context.Items["CspNonce"]}'");
    }

    [HumansFact]
    public async Task Csp_LibrarySources_AreSameOrigin()
    {
        var context = new DefaultHttpContext();
        var middleware = new CspNonceMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(context);

        var directives = context.Response.Headers.ContentSecurityPolicy.ToString().Split("; ");
        directives.Should().Contain("style-src 'self' 'unsafe-inline'").And.Contain("font-src 'self'");
    }
}
