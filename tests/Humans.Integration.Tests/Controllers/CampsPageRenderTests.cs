using System.Net;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Controllers;

/// <summary>Renders every Camps page through the real app.</summary>
/// <remarks>
/// <para>
/// Failures render as a 200 with degraded content: a missing <c>@@addTagHelper *, Humans.Camps</c> drops
/// <c>&lt;vc:my-camps&gt;</c>, a mis-bound key renders as its name, and only Spanish proves the satellites ship.
/// </para>
/// <para>
/// <c>Common_*</c>, <c>CityPlanning_*</c>, the Base facility enums and <c>Camp_Plural</c> stay shared, read through
/// <c>SharedLocalizer</c>: <c>Camp_Plural</c> because Shell and other sections render it too. The <c>NotContain</c>
/// checks catch a half-switched call site.
/// </para>
/// </remarks>
public class CampsPageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    /// <summary>
    /// Pages that render without a seeded camp. The detail, edit and season pages need a camp row, and seeding one is
    /// <c>Humans.Camps.Tests</c>' business.
    /// </summary>
    private static readonly string[] Pages =
    [
        "/Camps",
        "/Camps/Register",
        "/Camps/Admin",
        "/Camps/Admin/Roles",
        "/Camps/Admin/Roles/Create",
        "/Camps/Admin/Compliance",
    ];

    [HumansFact(Timeout = 120000)]
    public async Task CampsPages_Render_NoRawKeys()
    {
        var eventId = await Factory.SeedActiveEventAsync();
        var adminId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        // /Camps/Register redirects to the directory until an event has registration open.
        using (var scope = Factory.Services.CreateScope())
        {
            // Camps reads the caller itself; the season is opened as the signed-in Admin, as the page would.
            scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, adminId.ToString())], "test")),
            };
            await scope.ServiceProvider.GetRequiredService<Humans.Camps.Services.ICampManagement>()
                .OpenSeasonAsync(eventId);
        }

        foreach (var url in Pages)
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} must render");

            var html = await response.Content.ReadAsStringAsync();

            html.Should().NotContain("Camp_", $"GET {url} rendered a raw Camps resource key");
            html.Should().NotContain("Camps_", $"GET {url} rendered a raw Camps resource key");
            html.Should().NotContain("CampCard_", $"GET {url} rendered a raw CampCard key");

            // The mirror: a shared key read off the section set.
            html.Should().NotContain("Common_", $"GET {url} read a shared key off the section set");
            html.Should().NotContain("CityPlanning_", $"GET {url} read CityPlanning copy off the section set");
            html.Should().NotContain("Enum_", $"GET {url} rendered a raw enum key");
        }
    }

    [HumansFact(Timeout = 120000)]
    public async Task CampsIndex_Renders_OwnCopy()
    {
        await Factory.SeedActiveEventAsync();
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var html = await (await Client.GetAsync("/Camps")).Content.ReadAsStringAsync();

        html.Should().Contain("Barrio Guide",
            because: "Camps_Index_BarrioGuide resolves through IStringLocalizer<CampsResource>");
        html.Should().Contain("Kids Welcome",
            because: "Camps_Index_KidsWelcomeFilter is on the section's own filter bar");
        // An unbound <vc:> ships as inert markup, so assert the emitted modal id, not only the absence of "<vc:".
        html.Should().Contain("sectionHelp-Camps",
            because: "<vc:access-matrix section=\"Camps\" /> must bind and emit its modal");
    }

    /// <summary>
    /// <c>Camp_Plural</c> stayed in <c>SharedResource</c> because Shell's nav renders it; a mis-bind is a raw key on
    /// every camp page.
    /// </summary>
    [HumansFact(Timeout = 120000)]
    public async Task CampPluralKey_Renders_ResolvesBothSides()
    {
        await Factory.SeedActiveEventAsync();
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var sectionPage = await (await Client.GetAsync("/Camps/Register"))
            .Content.ReadAsStringAsync();
        sectionPage.Should().NotContain("Camp_Plural");

        var shellPage = await (await Client.GetAsync("/")).Content.ReadAsStringAsync();
        shellPage.Should().NotContain("Camp_Plural");
    }

    [HumansFact(Timeout = 120000)]
    public async Task CampsPages_Spanish_UseSatelliteAssemblies()
    {
        // HtmlEncoder escapes non-ASCII ("Guía" reaches the body as "Gu&#xED;a"), so the checks stay on ASCII runs.
        await Factory.SeedActiveEventAsync();
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        // Accept-Language doesn't reach a signed-in user: the PreferredLanguage provider short-circuits the chain. Switch
        // the way the UI does.
        var switcherPage = await (await Client.GetAsync("/Camps")).Content.ReadAsStringAsync();
        var token = ExtractAntiForgeryToken(switcherPage);
        token.Should().NotBeNullOrEmpty();
        await Client.PostAsync("/Language/SetLanguage", new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", token),
                new KeyValuePair<string, string>("culture", "es"),
            ]));

        var response = await Client.GetAsync("/Camps");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain("del Barrio");   // Camps_Index_BarrioGuide
        html.Should().Contain("Buscar");       // Camps_Index_SearchLabel
        html.Should().NotContain("Barrio Guide 2026");
        html.Should().NotContain("Camp_");
        html.Should().NotContain("Camps_");
    }

    private static string? ExtractAntiForgeryToken(string html)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            html,
            "name=\"__RequestVerificationToken\"[^>]{0,200}value=\"(?<token>[^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.None,
            TimeSpan.FromSeconds(5));

        return match.Success ? match.Groups["token"].Value : null;
    }
}
