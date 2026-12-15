using System.Net;
using AngleSharp.Html.Parser;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Controllers;

/// <summary>Renders the Development section through the real app.</summary>
/// <remarks>
/// <para>
/// The login page renders the section's
/// <c>_DevLoginPanel</c> by name (a miss throws), and the persona buttons are checked because an empty list renders an
/// empty panel.
/// </para>
/// <para>
/// Signing in proves <c>Section.Register</c>'s environment gate reads the host's environment: it fails closed, so a
/// broken key unregisters <c>DevPersonaSeeder</c> and every dev sign-in in the suite dies, rather than the seeders
/// reaching Production. The Production exclusion of the controller can't run under "Testing"; it throws on a name
/// miss instead.
/// </para>
/// </remarks>
public class DevelopmentPageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string SeedUrl = "/Development/Seed";

    private static readonly string[] ReferenceUrls =
    [
        "/Development", "/Development/Components", "/Development/ScreenRules",
        "/Development/DateFormats", "/Development/Translations",
    ];

    [HumansFact(Timeout = 120000)]
    public async Task ReferencePages_Anonymous_RequireSignIn()
    {
        foreach (var url in ReferenceUrls)
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.Found, url);
            response.Headers.Location?.AbsolutePath.Should().Be("/Account/Login", url);
        }
    }

    [HumansFact(Timeout = 180000)]
    public async Task ReferencePages_BeforeNameEntry_RenderTabs()
    {
        (await Client.GetAsync("/dev/login/guest")).StatusCode.Should().Be(HttpStatusCode.Found);
        await AssertReferenceTabsAsync();
    }

    [HumansFact(Timeout = 180000)]
    public async Task ReferencePages_Volunteer_RenderTabs()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        await AssertReferenceTabsAsync();
    }

    [HumansFact(Timeout = 180000)]
    public async Task Development_Admin_ShowsSeedLast()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        var parser = new HtmlParser();
        using var dashboard = await parser.ParseDocumentAsync(await Client.GetStringAsync("/Admin"));
        (dashboard.QuerySelector("a[data-group='Development']")?.GetAttribute("href")).Should().Be(ReferenceUrls[0]);

        var urls = ReferenceUrls.Append(SeedUrl).ToArray();
        foreach (var url in urls)
        {
            using var page = await parser.ParseDocumentAsync(await Client.GetStringAsync(url));
            page.QuerySelectorAll("nav.admin-tabs a").Select(a => a.GetAttribute("href")).Should().Equal(urls, url);
            (page.QuerySelector("nav.admin-tabs [aria-current='page']")?.GetAttribute("href")).Should().Be(url);
            page.QuerySelector("nav[aria-label='Development']").Should().BeNull("the shell already renders the tabs");
        }
    }

    private async Task AssertReferenceTabsAsync()
    {
        foreach (var url in ReferenceUrls)
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK, url);
            var html = await response.Content.ReadAsStringAsync();
            foreach (var tab in ReferenceUrls)
                html.Should().Contain($"href=\"{tab}\"", url);
            html.Should().NotContain("<page-header").And.NotContain($"href=\"{SeedUrl}\"");
            if (string.Equals(url, "/Development/Components", StringComparison.Ordinal))
                html.Should().Contain("Gate Support").And.Contain("Sample calendar event created")
                    .And.NotContain("AdminOnly element rendered.").And.NotContain("/ProvisionEmail");
        }
    }

    [HumansFact(Timeout = 120000)]
    public async Task ReflectionGalleries_Volunteer_RenderBothSources()
    {
        // Both galleries are reflection-built, so a broken binding renders an empty table; a 200 passes either way.
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        var formats = await (await Client.GetAsync("/Development/DateFormats")).Content.ReadAsStringAsync();
        formats.Should().Contain("IcalBasicDatePattern",
            because: "the gallery reflects over DateFormattingExtensions' pattern fields");
        formats.Should().Contain("Europe/Madrid");

        var translations = await (await Client.GetAsync("/Development/Translations")).Content.ReadAsStringAsync();
        // The positive half of the <page-header> check: the h1 the tag helper emits.
        translations.Should().Contain("<h1 class=\"mb-0\">",
            because: "<page-header> must render its h1, not merely be absent from the body");
        translations.Should().Contain(" keys",
            because: "the gallery reports the SharedResource key count it enumerated");
        translations.Should().Contain("Common_",
            because: "the page lists shared resource keys as data — the one place a raw key "
                   + "prefix in the body is correct rather than a missed carve");
    }

    [HumansFact(Timeout = 120000)]
    public async Task LoginPage_Renders_DevPanelPartial()
    {

        var response = await Client.GetAsync("/Account/Login");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var html = await response.Content.ReadAsStringAsync();
        html.Should().Contain("Dev login",
            because: "_DevLoginPanel.cshtml lives in Humans.Development and Shell finds it by name");
        html.Should().Contain("/dev/login/volunteer",
            because: "the panel enumerates the section-internal persona list");
        html.Should().Contain("/dev/login/users",
            because: "the panel's user-chooser link must still resolve the section's route");
        AssertTagHelpersRendered(html, "/Account/Login");
    }

    [HumansFact(Timeout = 120000)]
    public async Task UserChooser_Renders_UsesSharedTable()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var response = await Client.GetAsync("/dev/login/users");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var html = await response.Content.ReadAsStringAsync();
        // The em dash is HTML-encoded once the heading comes from the localizer.
        html.Should().Contain("Sign in as any human");
        // _Table resolves by name across parts; the built TableModel puts the seeded persona in a row.
        html.Should().Contain("<table");
        html.Should().Contain("dev-admin@localhost");
        AssertTagHelpersRendered(html, "/dev/login/users");
    }

    [HumansFact(Timeout = 120000)]
    public async Task DevLogin_Persona_RedirectsHome()
    {

        var response = await Client.GetAsync("/dev/login/volunteer");

        response.StatusCode.Should().Be(HttpStatusCode.Found);
        var location = response.Headers.Location;
        location.Should().NotBeNull();
        location.OriginalString.Should().StartWith("/",
            because: "the no-returnUrl branch redirects to Home/Index by string literal — "
                   + "HomeController is Shell's and the section cannot name it");

        var landing = await Client.GetAsync(location);
        landing.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Found);
    }

    [HumansFact(Timeout = 120000)]
    public async Task SeedEndpoints_Volunteer_IsDenied()
    {
        // Cookie auth redirects an authenticated-but-unauthorized request to AccessDeniedPath: a 302, not a 403.
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        var seedPage = await Client.GetAsync(SeedUrl);
        seedPage.StatusCode.Should().Be(HttpStatusCode.Found);
        (seedPage.Headers.Location?.AbsolutePath).Should().Be("/Account/AccessDenied");

        foreach (var url in new[] { $"{SeedUrl}/budget", $"{SeedUrl}/camp-roles", $"{SeedUrl}/demo", $"{SeedUrl}/scrub-contacts" })
        {
            var response = await Client.PostAsync(url, new StringContent(string.Empty));
            response.StatusCode.Should().Be(HttpStatusCode.Found, $"POST {url} must be gated");
            (response.Headers.Location?.AbsolutePath).Should().Be("/Account/AccessDenied",
                because: $"POST {url} must be denied, not sent to sign in");
        }
    }

    private static void AssertTagHelpersRendered(string html, string url)
    {
        // An unbound tag helper survives as its own start tag: a 200 with a missing widget.
        html.Should().NotContain("<page-header", $"GET {url} left a tag helper unrendered");
        // ReSharper can rewrite <vc:name> to <name-view-component>, which also renders inert.
        html.Should().NotContain("-view-component", $"GET {url} has a rewritten vc tag");
    }
}
