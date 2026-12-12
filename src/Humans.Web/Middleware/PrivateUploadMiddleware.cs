using Humans.Base.Interfaces;
using Humans.Issues.Contracts;
using Microsoft.AspNetCore.Authentication;

namespace Humans.Web.Middleware;

/// <summary>Applies access gates before the static-file middleware can serve private uploads.</summary>
internal sealed class PrivateUploadMiddleware(RequestDelegate next, IClientStatsTracker tracker)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = NormalizePath(context.Request.Path);
        // Feedback is removed; its historical screenshots are never served.
        if (path.StartsWithSegments("/uploads/profile-pictures", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/uploads/feedback", StringComparison.OrdinalIgnoreCase))
        {
            Reject(context);
            return;
        }

        if (path.StartsWithSegments("/uploads/issues", StringComparison.OrdinalIgnoreCase, out var remaining))
        {
            context.Response.Headers.CacheControl = "private, no-store";
            // Static files run before the normal authentication middleware.
            var authentication = await context.AuthenticateAsync();
            var allowed = false;
            if (authentication.Succeeded && authentication.Principal is { } principal)
            {
                context.User = principal;
                if (Guid.TryParse(remaining.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), out var issueId))
                {
                    var detail = await context.RequestServices.GetRequiredService<IIssueTriage>()
                        .GetIssueByIdAsync(issueId);
                    allowed = detail is not null && string.Equals(detail.ScreenshotStoragePath, path.Value![1..], StringComparison.Ordinal);
                }
            }

            if (!allowed)
            {
                Reject(context);
                return;
            }
        }

        await next(context);
    }

    private void Reject(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        // These requests stop before ClientStatsMiddleware. Keep the private path and query out of the buffer.
        tracker.RecordError(ClientStatsMiddleware.BuildEntry(context, StatusCodes.Status404NotFound) with
        {
            Url = "/uploads/[private]"
        });
    }

    private static PathString NormalizePath(PathString path)
    {
        var segments = new List<string>();
        foreach (var segment in (path.Value ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(segment, ".", StringComparison.Ordinal)) continue;
            if (string.Equals(segment, "..", StringComparison.Ordinal))
            {
                if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(segment);
        }
        return new PathString("/" + string.Join('/', segments));
    }
}
