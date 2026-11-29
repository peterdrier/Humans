using System.Net;

namespace Humans.Web.Hosting;

/// <summary>
/// What answers in place of Humans after a <see cref="Humans.Base.Hosting.StartupHaltException"/>: one page saying
/// what stopped, on an app with no database, caches or jobs behind it.
/// </summary>
internal static class StartupHaltPage
{
    public static void Map(WebApplication app, string reason)
    {
        // Healthy on purpose: this container has to take over from the old version, which would otherwise keep
        // running on a database that is part-way updated.
        app.MapGet("/health/live", () => Results.Ok());
        app.MapFallback(context => WriteAsync(context, reason));
    }

    internal static Task WriteAsync(HttpContext context, string reason)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.ContentType = "text/html; charset=utf-8";
        return context.Response.WriteAsync($"""
            <!doctype html>
            <html lang="en">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Humans is stopped</title></head>
            <body style="font-family: system-ui, sans-serif; max-width: 40rem; margin: 3rem auto; padding: 0 1rem">
            <h1>Humans is stopped</h1>
            <p>Humans stopped while updating its database, and will not start on a database that is part-way updated.</p>
            <p><strong>{WebUtility.HtmlEncode(reason)}</strong></p>
            <p>The same message is in the log. Production and Staging take a snapshot of the database before an update
            changes anything; restoring it is described in docs/database-restore-runbook.md.</p>
            </body>
            </html>
            """);
    }
}
