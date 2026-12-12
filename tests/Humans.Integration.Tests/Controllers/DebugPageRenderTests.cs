using System.Net;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Controllers;

/// <summary>Renders every Debug page through the real app.</summary>
/// <remarks>
/// Debug has no resource set or <c>wwwroot/</c>, so no raw-key or Spanish checks. What breaks here still returns 200:
/// unbound <c>&lt;page-header&gt;</c> and <c>&lt;vc:human&gt;</c> tags, and the
/// anonymous <c>/Debug/DbVersion</c> the deployment tooling polls. The telemetry shown is in-memory, so each page
/// renders headings, cards and its empty state.
/// </remarks>
public class DebugPageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private static (string Url, string Copy)[] Pages =>
    [
        ("/Debug/Logs", "Application Logs"),
        ("/Debug/HttpErrors", "HTTP Errors"),
        ("/Debug/DataMigrations", "Data migrations"),
        ("/Debug/Configuration", "Configuration Status"),
        ("/Debug/Database", "Cache hit rate"),
        ("/Debug/DbStats", "Database Query Statistics"),
        ("/Debug/CacheStats", "Cache Statistics"),
        ("/Debug/ClientStats", "Client Statistics"),
        ("/Debug/Timings", "Operation Timings"),
        ("/Debug/Sections", "Sections"),
    ];

    [HumansFact(Timeout = 120000)]
    public async Task DebugPages_Render_ApplyTagHelpers()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        foreach (var (url, copy) in Pages)
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} must render");

            var html = await response.Content.ReadAsStringAsync();
            html.Should().Contain(copy, $"GET {url} must render its own copy");

            // An unbound tag helper survives as its own element name: 200, nothing on screen.
            html.Should().NotContain("<page-header", $"GET {url} left a tag helper unrendered");

            // ReSharper can rewrite <vc:name> to <name-view-component>, which also renders inert.
            html.Should().NotContain("-view-component", $"GET {url} has a rewritten vc tag");
        }
    }

    [HumansFact(Timeout = 120000)]
    public async Task DbVersion_Anonymous_ReturnsMigrationJson()
    {

        var response = await Client.GetAsync("/Debug/DbVersion");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("appliedCount").And.Contain("sections");
    }

    [HumansFact(Timeout = 120000)]
    public async Task DebugPages_Volunteer_IsDenied()
    {
        // Cookie auth redirects an authenticated-but-unauthorized request to AccessDeniedPath: a 302, not a 403.
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        foreach (var url in new[] { "/Debug/Logs", "/Debug/Configuration", "/Debug/CacheStats" })
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.Found, $"GET {url} must be gated");
            response.Headers.Location?.AbsolutePath.Should().Be("/Account/AccessDenied",
                because: $"GET {url} must be denied, not sent to sign in");
        }

        // …and the anonymous exception is still reachable for the same persona.
        var dbVersion = await Client.GetAsync("/Debug/DbVersion");
        dbVersion.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
