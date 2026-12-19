using System.Security.Cryptography;

namespace Humans.Web.Middleware;

public class CspNonceMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var nonceBytes = RandomNumberGenerator.GetBytes(32);
        var nonce = Convert.ToBase64String(nonceBytes);
        context.Items["CspNonce"] = nonce;

        // Assigned, not appended: a status-code re-execute runs this again, and browsers enforce every CSP header.
        context.Response.Headers.ContentSecurityPolicy =
            $"default-src 'self'; " +
            $"script-src 'self' 'nonce-{nonce}' https://maps.googleapis.com https://maps.gstatic.com; " +
            "style-src 'self' 'unsafe-inline'; " +
            "font-src 'self'; " +
            "img-src 'self' https: data:; " +
            "connect-src 'self' https://maps.googleapis.com https://maps.gstatic.com https://places.googleapis.com https://server.arcgisonline.com https://tile.openstreetmap.org wss: ws:; " +
            "worker-src 'self' blob:; " +
            "frame-ancestors 'none'";

        await next(context);
    }
}
