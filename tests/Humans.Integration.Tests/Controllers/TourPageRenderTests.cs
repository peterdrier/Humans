using System.Net;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;
using Xunit;

namespace Humans.Integration.Tests.Controllers;

/// <summary>
/// Proves a table-less section RCL routes, resolves its own <c>_TourLayout</c> and renders. Failures are a 404
/// (controller not discovered) or a 200 with literal markup (missing <c>_ViewImports</c> line).
/// </summary>
public class TourPageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 60000)]
    public async Task TourPage_Anonymous_Renders()
    {
        var response = await Client.GetAsync("/Tour", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        html.Should().Contain("What is Humans");
        html.Should().Contain("People");
        html.Should().Contain("Organize");
        html.Should().Contain("Money");
        html.Should().Contain("Govern");
        html.Should().Contain("Communicate");
        html.Should().Contain("Humans for your burn");
        html.Should().Contain("href=\"/About\"");
    }

    [HumansFact(Timeout = 60000)]
    public async Task Welcome_Anonymous_LinksTour()
    {
        var ct = TestContext.Current.CancellationToken;

        var html = await (await Client.GetAsync("/Welcome", ct)).Content.ReadAsStringAsync(ct);

        html.Should().Contain("href=\"/Tour\"",
            because: "the Welcome landing is where anonymous visitors arrive (no-orphan-pages rule)");
    }

    [HumansFact(Timeout = 60000)]
    public async Task TourPage_Anonymous_HeaderLinksHome()
    {
        var ct = TestContext.Current.CancellationToken;

        var html = await (await Client.GetAsync("/Tour", ct)).Content.ReadAsStringAsync(ct);

        html.Should().Contain("tour-header",
            because: "the landing page uses its own layout, whose fixed header bar is the chrome");
        html.Should().Contain("href=\"/\"",
            because: "the header bar must offer the way back into Humans (no-orphan-pages rule)");
    }

    [HumansFact(Timeout = 60000)]
    public async Task TourPage_InlineScript_CarriesCspNonce()
    {
        var ct = TestContext.Current.CancellationToken;

        var html = await (await Client.GetAsync("/Tour", ct)).Content.ReadAsStringAsync(ct);

        html.Should().MatchRegex("<script nonce=\"[^\"]+\">document\\.documentElement",
            because: "without Humans.Base's tag helpers in the section's _ViewImports the browser blocks the script");
    }

    [HumansFact(Timeout = 60000)]
    public async Task Tour_SignedIn_LinkedFromDashboardTile()
    {
        // The signed-in top nav is too busy for a Tour slot; members get a dashboard action
        // card instead.
        var ct = TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var homeHtml = await (await Client.GetAsync("/", ct)).Content.ReadAsStringAsync(ct);
        homeHtml.Should().Contain("href=\"/Tour\"", because: "the dashboard Tour tile is the member-facing entry");
    }
}
