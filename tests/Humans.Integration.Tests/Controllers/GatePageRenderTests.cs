using System.Net;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Controllers;

/// <summary>Renders every Gate page through the real app.</summary>
/// <remarks>
/// The kiosk <c>_ViewStart</c> names the section's own <c>_GateLayout</c> by string, which resolves (or throws) only at
/// request time, and an RCL asset can lose its <c>?v=</c> hash silently. Gate has no resource set: the kiosk is
/// English-only by design.
/// </remarks>
public class GatePageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string GateCssPath = "/_content/Humans.Gate/css/gate/gate.css";
    private const string GateJsPath = "/_content/Humans.Gate/js/gate/gate.js";
    private const string GateKeypadJsPath = "/_content/Humans.Gate/js/gate/gate-keypad.js";

    [HumansFact(Timeout = 60000)]
    public async Task ScanTerminal_Renders_UsesKioskLayout()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var response = await Client.GetAsync("/Gate", ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync(ct);

        // Body class and title suffix come from _GateLayout.
        html.Should().Contain("gate-kiosk",
            because: "the kiosk _ViewStart names _GateLayout by string; it must still resolve "
                   + "now that the layout lives in the section's own Views/Shared");
        html.Should().Contain("· Gate</title>");
        html.Should().Contain("Scan a ticket");
        html.Should().Contain("Supervisor override");
    }

    [HumansFact(Timeout = 60000)]
    public async Task KioskPages_StaticAssets_HaveCacheHash()
    {
        // An RCL asset comes from the static-web-assets manifest; a file provider that can't see it emits the bare href
        // with no ?v= rather than failing.
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var html = await (await Client.GetAsync("/Gate", ct)).Content.ReadAsStringAsync(ct);

        html.Should().Contain($"href=\"{GateCssPath}?v=");
        html.Should().Contain($"src=\"{GateKeypadJsPath}?v=");
        html.Should().Contain(GateJsPath + "?v=",
            because: "gate.js is imported through IFileVersionProvider rather than a tag helper");
    }

    [HumansFact(Timeout = 60000)]
    public async Task StaticAssets_Served_FromOwnRCL()
    {
        // An href resolving doesn't mean the file is served.
        var ct = Xunit.TestContext.Current.CancellationToken;

        foreach (var asset in new[] { GateCssPath, GateJsPath, GateKeypadJsPath })
        {
            var response = await Client.GetAsync(asset, ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {asset} must be served");
        }
    }

    [HumansFact(Timeout = 60000)]
    public async Task GatePages_Render_ApplyTagHelpers()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var pages = new (string Url, string Copy)[]
        {
            ("/Gate", "Scan a ticket"),
            ("/Gate/Report", "Arrivals"),
        };

        foreach (var (url, copy) in pages)
        {
            var response = await Client.GetAsync(url, ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} must render");

            var html = await response.Content.ReadAsStringAsync(ct);
            html.Should().Contain(copy, $"GET {url} must render its own copy");
        }
    }

    [HumansFact(Timeout = 60000)]
    public async Task Report_RendersInAdminLayout()
    {
        // The mirror case: section views resolving Shell's _AdminLayout.
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var html = await (await Client.GetAsync("/Gate/Report", ct)).Content.ReadAsStringAsync(ct);
        html.Should().NotContain("gate-kiosk", "the arrivals report is a desktop admin page");
        html.Should().Contain("admin", "the arrivals report must render through the admin chrome");
    }
}
