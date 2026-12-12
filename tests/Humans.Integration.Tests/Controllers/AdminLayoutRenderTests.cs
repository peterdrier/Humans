using Humans.Base.ViewComponents;
using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Humans.Problems.Contracts;
using Humans.Shifts.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.Integration.Tests.Controllers;

/// <summary>
/// The admin and member chrome still reaches every page that names it.
/// </summary>
/// <remarks>
/// Layouts and partials resolve by name at runtime, so a miss is no compile error and, for a partial, not even a
/// runtime one: it ships as a 200 with the nav, sidebar and section name absent. So the assertions are on markers only
/// the chrome emits, never on the status code alone. The render tests cover one page per assembly; the source scans
/// cover every call site.
/// </remarks>
public partial class AdminLayoutRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    // [^;]* spans lines: the Shell's _ViewStart picks the layout in a multi-line conditional.
    [GeneratedRegex("Layout\\s*=[^;]*\"_AdminLayout\"", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AdminLayoutAssignment();

    [GeneratedRegex("<partial\\s+name=\"(?<name>[^\"]+)\"", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PartialTag();

    /// <summary><c>class="active"</c> on the sidebar group row's anchor.</summary>
    [GeneratedRegex("<a class=\"active\" data-group=", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ActiveSidebarLink();

    [GeneratedRegex("<a class=\"active\" aria-current=\"page\"", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ActiveTab();

    /// <summary>Set only by <c>_AdminLayout</c>; the member <c>_Layout</c> has no such class.</summary>
    private const string AdminShellMarker = "admin-shell";

    /// <summary><c>_AdminLayout</c>'s own copy, in no other view.</summary>
    private const string AdminNavMarker = "Exit admin";

    /// <summary>Rendered from inside both layouts.</summary>
    private const string LoginPartialMarker = "data-testid=\"user-nav\"";

    /// <summary>
    /// Representative admin pages, from URLs each section's render test proves reachable for Admin.
    /// The second element identifies the owning section in failure output.
    /// </summary>
    private static (string Url, string Site)[] AdminPages =>
    [
        ("/Audit", "Humans.Audit"),
        ("/Budget/Admin", "Humans.Budget"),
        ("/Campaigns/Admin", "Humans.Campaigns"),
        ("/Cantina/Roster", "Humans.Cantina"),
        ("/Legal/Admin/Documents", "Humans.Consent"),
        ("/Debug/Logs", "Humans.Debug"),
        ("/Shifts/Admin/EarlyEntry", "Humans.EarlyEntry"),
        ("/Email/EmailOutbox", "Humans.Email"),
        ("/Finance/Creditors", "Humans.Finance"),
        ("/Google", "Humans.Google"),
        ("/Governance/BoardVoting", "Humans.Governance"),
        ("/Governance/Applications/Admin", "Humans.Governance"),
        ("/MailerLite/Admin", "Humans.MailerLite"),
        ("/Permissions/Admin", "Humans.Permissions"),
        ("/Consent/ReviewQueue", "Humans.Consent"),
        ("/Scanner", "Humans.Scanner"),
        ("/Shifts/Dashboard", "Humans.Shifts"),
        ("/Shifts/Summary", "Humans.Shifts"),
        ("/Store/Admin/Catalog", "Humans.Store"),
        ("/Tickets", "Humans.Tickets"),
    ];

    [HumansFact(Timeout = 600000)]
    public async Task AdminLayout_EachAssembly_WrapsPage()
    {
        await SeedActiveBurnAsync();
        var adminId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var pages = AdminPages
            .Append(($"/Users/Admin/{adminId}", "Humans.Users"))
            .ToList();

        foreach (var (url, site) in pages)
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} must render ({site})");

            var html = await response.Content.ReadAsStringAsync();

            html.Should().Contain(AdminShellMarker,
                $"GET {url} did not render inside _AdminLayout — a layout that fails to resolve "
                + $"across application parts takes the whole admin shell off the page ({site})");
            html.Should().Contain(AdminNavMarker,
                $"GET {url} reached the admin body class but not the admin nav ({site})");
            html.Should().Contain(LoginPartialMarker,
                $"GET {url}: _AdminLayout's <partial name=\"_LoginPartial\" /> did not render — "
                + $"an unresolved partial is silent, not an error ({site})");

            html.Should().NotContain("<partial ", $"GET {url} left a <partial> tag helper unbound ({site})");
        }
    }

    /// <summary>A full Admin sees every sidebar group.</summary>
    /// <remarks>
    /// The E2E suite runs on QA, where <c>/dev/login/admin</c> is a 404, so the Admin row can only live here. Derived
    /// from <see cref="AdminNavComposition"/>, never a pinned list. A group with no visible item has no row, so the
    /// groups whose every item is <c>AdminOnly</c> (Campaigns, Email) cover the Admin-only gate.
    /// </remarks>
    [HumansFact(Timeout = 180000)]
    public async Task Sidebar_Admin_ShowsEveryGroup()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var response = await Client.GetAsync("/Admin");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();

        var groups = AdminNavComposition.Compose(
            Factory.Services.GetRequiredService<IEnumerable<ISectionAdminNav>>());

        // A group whose every item is gated to another environment (Development's seed tools) has no row here.
        var environment = Factory.Services.GetRequiredService<IWebHostEnvironment>();
        foreach (var group in groups.Where(g => g.Items.Any(i => i.EnvironmentGate?.Invoke(environment) ?? true)))
        {
            html.Should().Contain($"data-group=\"{group.Label}\"",
                $"an Admin must see the '{group.Label}' sidebar group");
        }
    }

    /// <summary>The dashboard renders its summary, and the layout's <c>authorize-policy</c> attributes are bound.</summary>
    [HumansFact(Timeout = 120000)]
    public async Task AdminDashboard_Renders_BindsAuthorizePolicy()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var response = await Client.GetAsync("/Admin");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain("Operations", "the dashboard must render the operations desk");
        html.Should().Contain("Active users").And.Contain("Last 5 min").And.Contain("Last hour").And.Contain("Last 24h");
        html.Should().Contain("Find an order").And.Contain("Open issues");
        html.Should().Contain("href=\"/Scanner\"").And.Contain("href=\"/Gate/Report\"").And.Contain("href=\"/Barrios/Admin\"");
        html.Should().Contain("sent in 24h").And.Contain("Volunteer roster")
            .And.Contain("Compare groups").And.Contain("New accounts")
            .And.NotContain("More statistics").And.NotContain("userVenn");

        using var document = await new HtmlParser().ParseDocumentAsync(html);
        document.QuerySelectorAll("#community > .tab-content > .tab-pane").Select(p => p.Id)
            .Should().Equal("community-overview", "community-compare", "community-activity");
        document.QuerySelectorAll("#community-compare > [data-group-name]").Length.Should()
            .Be(document.QuerySelectorAll("#community-group option").Length, "empty groups must not swallow later groups");

        // The tag helper strips the attribute from elements it lets through, so one that keeps it was never bound.
        html.Should().NotContain("authorize-policy", "an unbound authorize-policy leaves the element visible to everyone");
    }

    [HumansFact(Timeout = 120000)]
    public async Task AdminDashboard_TicketsAdmin_OmitsCommunityBreakdowns()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, new DevPersona("tickets-admin"));

        var html = await Client.GetStringAsync("/Admin");

        html.Should().Contain("Find an order").And.NotContain("Volunteer roster")
            .And.NotContain("data-community-series").And.NotContain("marketing");
    }

    [HumansFact(Timeout = 120000)]
    public async Task AdminDashboard_LiveProblem_AppearsOnceAboveActivity()
    {
        var contributor = Substitute.For<IProblemsFanout>();
        contributor.GetProblemsAsync(Arg.Any<CancellationToken>()).Returns([
            new Problem("test/unassigned", "Workgroups", TileSeverity.Warning,
                "Example group has no coordinator.", "Review group", "/Workgroups/example")
        ]);
        await using var host = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton(contributor)));
        using var client = host.CreateClient();
        await client.GetAsync($"/dev/login/{DevPersona.Admin.Slug}");

        var html = await client.GetStringAsync("/Admin");
        using var page = await new HtmlParser().ParseDocumentAsync(html);

        page.QuerySelectorAll("main h1, #problems-heading, #admin-activity")
            .Select(heading => heading.TextContent.Trim()).Should().Equal("Operations", "Problems", "Active users");
        page.QuerySelector("a[href='/Workgroups/example']")!.TextContent.Should().Contain("Review group");
    }

    /// <summary>
    /// The top bar names the group, and exactly one sidebar row and one tab are active.
    /// </summary>
    /// <remarks>
    /// Regression guard: a controller-only match lit up every item under <c>controller=Debug</c>.
    /// </remarks>
    [HumansFact(Timeout = 120000)]
    public async Task AdminPage_ShowsOnlyItsOwnPlace()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        foreach (var (url, group, item) in new[]
                 {
                     ("/Debug/Logs", "Debug", "Logs"),
                     ("/Debug/DbStats", "Debug", "DB stats"),
                 })
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} must render");
            var html = await response.Content.ReadAsStringAsync();

            html.Should().Contain($"<span class=\"section-name\">{group}</span>", $"GET {url}'s top bar must name its group");
            html.Should().Contain($">{item}<", $"GET {url}'s tabs must list its own item");

            ActiveSidebarLink().Matches(html).Count.Should().Be(1, $"GET {url} must light exactly one sidebar row");
            ActiveTab().Matches(html).Count.Should().Be(1,
                $"GET {url} lit more than one tab — the ddfdb6c1 shape, where the active "
                + "match was on controller alone and every item under it went active together");
        }
    }

    /// <summary>
    /// The pill renders only when <c>AuthorizationPillFilter</c> set <c>ViewData["AuthPillRoles"]</c>, so a 200 proves
    /// nothing; the pill's own text is the marker.
    /// </summary>
    [HumansFact(Timeout = 120000)]
    public async Task AuthorizationPill_Renders_InsideAdminLayout()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var response = await Client.GetAsync("/Debug/Logs");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var html = await response.Content.ReadAsStringAsync();
        html.Should().Contain("auth-pill",
            "_AdminLayout's <partial name=\"_AuthorizationPill\" /> must resolve — it moved out of "
            + "Humans.UI alongside its only two renderers");
        html.Should().MatchRegex(@"auth-pill"">\s*<i [^>]*></i>\s*\w",
            "the pill must carry AuthorizationPillFilter's text, not just an empty wrapper");
    }

    [HumansFact(Timeout = 120000)]
    public async Task MemberLayout_Renders_ChromePartials()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var response = await Client.GetAsync("/Shifts");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var html = await response.Content.ReadAsStringAsync();
        html.Should().NotContain(AdminShellMarker, "/Shifts renders in the member shell, not the admin one");
        html.Should().Contain("/Language/SetLanguage",
            "_LanguageChooser posts each language to LanguageController — an unresolved partial "
            + "leaves the topbar with no language switch and no error");
        html.Should().Contain(LoginPartialMarker,
            "_Layout's <partial name=\"_LoginPartial\" /> must resolve from Humans.Web");
    }

    /// <summary>
    /// Every <c>Layout = "_AdminLayout"</c> resolves to exactly one file, in Shell's <c>Views/Shared</c>. Two copies
    /// would be worse than none: whichever the view engine found first would win, per request.
    /// </summary>
    [HumansFact]
    public void AdminLayout_EachCallSite_ResolvesToShell()
    {
        var src = Path.Combine(FindRepoRoot(), "src");

        var callSites = RazorViews(src)
            .Where(f => AdminLayoutAssignment().IsMatch(File.ReadAllText(f)))
            .ToList();

        callSites.Should().NotBeEmpty("the admin layout would otherwise be dead");

        var layouts = RazorViews(src)
            .Where(f => Path.GetFileName(f).Equals("_AdminLayout.cshtml", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .ToList();

        layouts.Should().ContainSingle(
            $"{callSites.Count} call sites resolve _AdminLayout by name alone; a second copy in "
            + "another application part would win for some of them and not others, silently");
        layouts[0].Should().Be("Humans.Web/Views/Shared/_AdminLayout.cshtml",
            "the chrome is the Shell's since G5 lane 4b-ii — a section may not reference Shell, so "
            + "no section can own the layout every section's admin pages sit in");
    }

    /// <summary>
    /// Every <c>&lt;partial name="…"/&gt;</c> the two layouts render resolves to exactly one file. A partial left
    /// behind still compiles and returns 200; it just renders nothing.
    /// </summary>
    [HumansFact]
    public void LayoutPartials_EachOne_ResolvesToOneFile()
    {
        var src = Path.Combine(FindRepoRoot(), "src");
        var views = RazorViews(src).ToList();

        var layouts = views
            .Where(f => Path.GetFileName(f) is "_Layout.cshtml" or "_AdminLayout.cshtml")
            .ToList();
        layouts.Should().NotBeEmpty();

        var partialNames = layouts
            .SelectMany(f => PartialTag().Matches(File.ReadAllText(f))
                .Select(m => m.Groups["name"].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        partialNames.Should().NotBeEmpty("both layouts render chrome partials by name");

        foreach (var name in partialNames)
        {
            views
                .Where(f => Path.GetFileName(f).Equals($"{name}.cshtml", StringComparison.Ordinal))
                .Should().ContainSingle(
                    $"the layouts render <partial name=\"{name}\" />, which resolves by name across "
                    + "application parts — zero copies renders nothing and two is a coin flip, and "
                    + "neither is an error");
        }
    }

    /// <summary>
    /// Shifts pages redirect when no burn is active, and a 302 proves nothing about chrome. Seeded through the
    /// section's verb because its Singleton view is warmed before the test body runs.
    /// </summary>
    private async Task SeedActiveBurnAsync()
    {
        var eventId = await Factory.SeedActiveEventAsync();
        using var scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IShiftSeeding>()
            .SetShiftBrowsingOpenAsync(eventId, isOpen: true);
    }

    private static IEnumerable<string> RazorViews(string srcRoot) =>
        Directory
            .EnumerateFiles(srcRoot, "*.cshtml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Humans.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }
}
