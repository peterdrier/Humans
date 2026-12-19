using System.Net;
using System.Text;
using AngleSharp.Html.Parser;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Humans.Integration.Tests.Localization;

/// <summary>
/// Localization-coverage sweep. Renders the whole app through the pseudo-localizer
/// (<see cref="PseudoLocalizationWebApplicationFactory"/>) so every localized string is
/// bracketed, then crawls every GET page and checks the rendered text:
/// <list type="bullet">
///   <item>Public pages (anonymous / <c>AppAccess</c>): unbracketed prose = hard-coded string that should be localized.</item>
///   <item>Admin/role-gated pages: bracketed text = a string that should have stayed English-only.</item>
/// </list>
/// Report-only: it never fails on findings, but writes <c>localization-sweep-report.md</c> at the repo root and echoes
/// it to test output. It's a maintenance sweep, not a per-build blocker.
/// </summary>
public sealed class LocalizationCoverageSweep(
    HumansTestDatabase database,
    ITestOutputHelper output)
{
    /// <summary>
    /// Off in normal runs: it boots a second app host and crawls every page. Set <c>RUN_LOCALIZATION_SWEEP=1</c> on top
    /// of the project's own opt-in to run it.
    /// </summary>
    public static bool SweepEnabled =>
        string.Equals(Environment.GetEnvironmentVariable("RUN_LOCALIZATION_SWEEP"), "1", StringComparison.Ordinal);

    [HumansFact(
        Timeout = 600_000,
        Skip = "Set HUMANS_INTEGRATION_TESTS=1 and RUN_LOCALIZATION_SWEEP=1 to run the localization-coverage sweep (bi-weekly maintenance job).",
        SkipUnless = nameof(SweepEnabled))]
    public async Task Pages_PublicOnly_AreLocalized()
    {
        // Built here, not injected as a fixture, which would pay for the second boot on runs that skip the sweep.
        var connectionString = await database.CloneTemplateAsync(
            "pseudo_localization", CancellationToken.None);
        await using var factory = new PseudoLocalizationWebApplicationFactory(connectionString);
        await factory.InitializeAsync();

        var fixture = await ScreenFixture.CreateAsync(factory);
        var samples = await ScreenScenarios.CreateAsync(factory, fixture);
        var catalog = SweepRouteCatalog.Build(factory.Services, new ScreenExamples(fixture, samples));

        var clients = new Dictionary<string, HttpClient>(StringComparer.Ordinal);
        foreach (var actor in catalog.Crawlable.Select(r => r.Actor).Distinct(StringComparer.Ordinal))
        {
            var client = CreateClient(factory);
            clients.Add(actor, client);
            if (!string.Equals(actor, "anonymous", StringComparison.Ordinal))
            {
                using var login = await client.GetAsync($"/dev/login/{actor}");
                login.StatusCode.Should().Be(HttpStatusCode.Redirect, $"fixture {actor} must log in");
            }
        }

        // Page two requires a wizard session. Start anonymously and leave the draft unanswered.
        var visitor = clients["anonymous"];
        using var introduction = await new HtmlParser().ParseDocumentAsync(await visitor.GetStringAsync("/Survey/screen-poll"));
        var token = introduction.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value")
            ?? throw new InvalidOperationException("The survey intro has no antiforgery token.");
        using var fields = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["__RequestVerificationToken"] = token,
            ["culture"] = "en",
            ["anonymity"] = "Anonymous",
        });
        using var started = await visitor.PostAsync("/Survey/screen-poll/Start", fields);
        started.Headers.Location?.OriginalString.Should().Be("/Survey/screen-poll/Page");

        // After sign-in, so the personas' own data is in it.
        var allowList = await SweepAllowList.LoadAsync(connectionString, CancellationToken.None);

        var results = new List<RouteScanResult>(catalog.Crawlable.Count);
        foreach (var route in catalog.Crawlable)
        {
            var client = clients[route.Actor];
            results.Add(await ScanRouteAsync(client, route, allowList));
        }

        var report = SweepReport.Build(results, catalog.SkippedParamRoutes);
        var path = SweepReport.Write(report);

        output.WriteLine(report);
        output.WriteLine($"{Environment.NewLine}Full report written to: {path}");

        results.Should().NotBeEmpty("the sweep must crawl at least one page");
    }

    private static HttpClient CreateClient(PseudoLocalizationWebApplicationFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static string? LocationOf(HttpResponseMessage response)
    {
        if (response.Headers.Location is not { } location)
            return null;
        return location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
    }

    private static async Task<RouteScanResult> ScanRouteAsync(
        HttpClient client, RouteCandidate route, SweepAllowList allowList)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, route.Url);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request);
        }
        catch (Exception ex)
        {
            return RouteScanResult.Error(route, $"{ex.GetType().Name}: {ex.Message}");
        }

        using var received = response;
        var status = (int)response.StatusCode;
        if (route.IsFile)
            return await ScanFileAsync(route, response);
        if (response.StatusCode != HttpStatusCode.OK)
            return RouteScanResult.NonOk(route, status, LocationOf(response));

        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (!string.Equals(contentType, "text/html", StringComparison.OrdinalIgnoreCase))
            return RouteScanResult.NonHtml(route, status, contentType);

        if (route.Template is not null)
        {
            // A 200 on an error page or a different action is a coverage gap.
            var expected = $"{route.Controller}/{route.Action}";
            if (!response.Headers.TryGetValues("X-Screen-Action", out var actions)
                || !actions.Contains(expected, StringComparer.Ordinal)
                || !response.Headers.TryGetValues("X-Screen-Result", out var results)
                || !results.Any(value => value is "ViewResult" or "PartialViewResult"))
                return RouteScanResult.Error(route, $"Expected a view from {expected} for {route.Actor}.");
        }

        var html = await response.Content.ReadAsStringAsync();
        var isPublic = route.Audience == Audience.Public;
        var runs = RenderedTextScanner.ExtractTextRuns(
            html, isPublic ? SweepAllowList.SkippedElementsFor(route.Url) : null);

        var findings = isPublic
            ? runs.Where(r => !RenderedTextScanner.HasMarker(r) && !allowList.Allows(r)).Distinct(StringComparer.Ordinal).ToList()
            : [.. runs.Where(RenderedTextScanner.HasMarker).Distinct(StringComparer.Ordinal)];

        return RouteScanResult.Scanned(route, status, findings);
    }

    private static readonly (string Type, byte[] Magic, string Name)[] Signatures =
    [
        ("image/png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "PNG"),
        ("application/pdf", "%PDF-"u8.ToArray(), "PDF"),
    ];

    /// <summary>A file fixture passes with its own action's file result, the expected type and that type's signature.</summary>
    private static async Task<RouteScanResult> ScanFileAsync(RouteCandidate route, HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        var type = response.Content.Headers.ContentType?.MediaType;
        var expected = $"{route.Controller}/{route.Action}";
        if (response.StatusCode != HttpStatusCode.OK
            || !response.Headers.TryGetValues("X-Screen-Action", out var actions) || !actions.Contains(expected, StringComparer.Ordinal)
            || !response.Headers.TryGetValues("X-Screen-Result", out var kinds) || !kinds.Any(k => k.StartsWith("File", StringComparison.Ordinal)))
            return RouteScanResult.File(route, status, $"no file from {expected} ({type ?? "no content type"})", verified: false);

        var body = await response.Content.ReadAsByteArrayAsync();
        if (string.Equals(type, "text/csv", StringComparison.OrdinalIgnoreCase))
        {
            var header = Encoding.UTF8.GetString(body).TrimStart('\uFEFF').Split('\n')[0];
            return RouteScanResult.File(route, status, $"{type}, header `{header.Trim()}`", verified: header.Contains(',', StringComparison.Ordinal));
        }

        foreach (var (signatureType, magic, name) in Signatures)
        {
            if (string.Equals(type, signatureType, StringComparison.OrdinalIgnoreCase))
                return RouteScanResult.File(route, status, $"{type}, {name} signature", body.AsSpan().StartsWith(magic));
        }
        return RouteScanResult.File(route, status, $"{type ?? "no content type"}, no known signature", verified: false);
    }
}

internal enum ScanOutcome
{
    Scanned,
    NonOk,
    NonHtml,
    Error,
    FileVerified,
    FileFailed,
}

internal sealed record RouteScanResult(
    RouteCandidate Route,
    ScanOutcome Outcome,
    int StatusCode,
    string? Detail,
    IReadOnlyList<string> Findings)
{
    public static RouteScanResult Scanned(RouteCandidate route, int status, IReadOnlyList<string> findings) =>
        new(route, ScanOutcome.Scanned, status, null, findings);

    public static RouteScanResult NonOk(RouteCandidate route, int status, string? location) =>
        new(route, ScanOutcome.NonOk, status, location, []);

    public static RouteScanResult NonHtml(RouteCandidate route, int status, string? contentType) =>
        new(route, ScanOutcome.NonHtml, status, contentType, []);

    public static RouteScanResult Error(RouteCandidate route, string error) =>
        new(route, ScanOutcome.Error, 0, error, []);

    public static RouteScanResult File(RouteCandidate route, int status, string detail, bool verified) =>
        new(route, verified ? ScanOutcome.FileVerified : ScanOutcome.FileFailed, status, detail, []);
}

internal static class SweepReport
{
    private const int MaxRunLength = 160;

    public static string Build(IReadOnlyList<RouteScanResult> results, IReadOnlyList<string> skippedParamRoutes)
    {
        var scanned = results.Where(r => r.Outcome == ScanOutcome.Scanned).ToList();
        var publicWithBare = scanned
            .Where(r => r.Route.Audience == Audience.Public && r.Findings.Count > 0)
            .OrderBy(r => r.Route.Url, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var adminWithLocalized = scanned
            .Where(r => r.Route.Audience == Audience.Restricted && r.Findings.Count > 0)
            .OrderBy(r => r.Route.Url, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var nonOk = results.Where(r => r.Outcome == ScanOutcome.NonOk).ToList();
        var nonHtml = results.Where(r => r.Outcome == ScanOutcome.NonHtml).ToList();
        var errors = results.Where(r => r.Outcome == ScanOutcome.Error).ToList();
        var files = results.Where(r => r.Route.IsFile).ToList();
        var pages = results.Count - files.Count;

        var sb = new StringBuilder();
        sb.AppendLine("# Localization coverage sweep");
        sb.AppendLine();
        sb.AppendLine("Rendered through the pseudo-localizer (every localized string is bracketed `⟦…⟧`).");
        sb.AppendLine("Unbracketed prose on a public page = not localized; bracketed text on an admin page = should be English-only.");
        sb.AppendLine();

        sb.AppendLine("## Summary");
        sb.AppendLineInv($"- Crawlable GET pages: {pages}");
        sb.AppendLineInv($"- Scanned (200 text/html): {scanned.Count}");
        sb.AppendLineInv($"- Public pages with hard-coded text: {publicWithBare.Count}");
        sb.AppendLineInv($"- Admin pages with localized text: {adminWithLocalized.Count}");
        sb.AppendLineInv($"- Coverage gaps — non-200 responses: {nonOk.Count}");
        sb.AppendLineInv($"- Non-HTML responses (skipped): {nonHtml.Count}");
        sb.AppendLineInv($"- Request errors: {errors.Count}");
        sb.AppendLineInv($"- Coverage gaps — parameterized routes (need seed data): {skippedParamRoutes.Count}");
        sb.AppendLineInv($"- File and image fixtures (not pages): {files.Count(f => f.Outcome == ScanOutcome.FileVerified)} of {files.Count} verified");
        sb.AppendLine();

        sb.AppendLine("## Public pages — hard-coded strings that should be localized");
        if (publicWithBare.Count == 0)
        {
            sb.AppendLine("_None._");
        }
        foreach (var result in publicWithBare)
        {
            sb.AppendLine();
            sb.AppendLineInv($"### {result.Route.Url}  ({result.Route.Controller}/{result.Route.Action})");
            var likelyStatic = result.Findings.Where(f => !IsLikelyDynamic(f)).ToList();
            var likelyDynamic = result.Findings.Where(IsLikelyDynamic).ToList();
            foreach (var finding in likelyStatic)
                sb.AppendLineInv($"- {Display(finding)}");
            foreach (var finding in likelyDynamic)
                sb.AppendLineInv($"- _(likely dynamic data)_ {Display(finding)}");
        }
        sb.AppendLine();

        sb.AppendLine("## Admin pages — localized strings that should be English-only");
        if (adminWithLocalized.Count == 0)
        {
            sb.AppendLine("_None._");
        }
        foreach (var result in adminWithLocalized)
        {
            sb.AppendLine();
            sb.AppendLineInv($"### {result.Route.Url}  ({result.Route.Controller}/{result.Route.Action})");
            foreach (var finding in result.Findings)
                sb.AppendLineInv($"- {Display(finding)}");
        }
        sb.AppendLine();

        AppendList(sb, "## Coverage gaps — non-200 responses", nonOk
            .OrderBy(r => r.Route.Url, StringComparer.OrdinalIgnoreCase)
            .Select(r => FormattableString.Invariant(
                $"{r.Route.Url} ({r.Route.Controller}/{r.Route.Action}) → {r.StatusCode}{(r.Detail is null ? "" : $" {r.Detail}")} [{r.Route.Audience}]")));

        AppendList(sb, "## Non-HTML responses (skipped)", nonHtml
            .OrderBy(r => r.Route.Url, StringComparer.OrdinalIgnoreCase)
            .Select(r => $"{r.Route.Url} ({r.Route.Controller}/{r.Route.Action}) → {r.Detail ?? "?"}"));

        AppendList(sb, "## Request errors", errors
            .Select(r => $"{r.Route.Url} ({r.Route.Controller}/{r.Route.Action}) → {r.Detail}"));

        AppendList(sb, "## File and image fixtures (not pages)", files
            .Select(r => $"{r.Route.Template} — {r.Route.Actor} — {(r.Outcome == ScanOutcome.FileVerified ? "verified" : "FAILED")} {r.StatusCode} — {r.Detail}"));
        AppendList(sb, "## Fixture pages (requested directly without redirects)", results
            .Where(r => r.Route.Template is not null && !r.Route.IsFile)
            .Select(r => $"{r.Route.Template} — {r.Route.Actor} — {r.Outcome} {r.StatusCode} — {r.Route.Url}"));
        AppendList(sb, "## Coverage gaps — parameterized routes (need seed data)", skippedParamRoutes);

        return sb.ToString();
    }

    private static void AppendLineInv(this StringBuilder sb, FormattableString line) =>
        sb.AppendLine(FormattableString.Invariant(line));

    public static string Write(string report)
    {
        var path = Path.Combine(FindRepoRoot(), "localization-sweep-report.md");
        File.WriteAllText(path, report);
        return path;
    }

    // Separates obvious dynamic data (emails, seeded persona tokens) from real hard-coded literals.
    private static bool IsLikelyDynamic(string run)
    {
        var value = run.Trim();
        return value.Contains('@', StringComparison.Ordinal)
            || value.StartsWith("dev-", StringComparison.OrdinalIgnoreCase);
    }

    private static string Display(string run)
    {
        var trimmed = run.Trim();
        if (trimmed.Length > MaxRunLength)
            trimmed = trimmed[..MaxRunLength] + "…";
        return "`" + trimmed.Replace('`', '\'') + "`";
    }

    private static void AppendList(StringBuilder sb, string heading, IEnumerable<string> items)
    {
        var list = items.ToList();
        sb.AppendLine(heading);
        if (list.Count == 0)
        {
            sb.AppendLine("_None._");
        }
        else
        {
            foreach (var item in list)
                sb.AppendLineInv($"- {item}");
        }
        sb.AppendLine();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Humans.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }
}
