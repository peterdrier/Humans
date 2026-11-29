using System.Net;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Controllers;

/// <summary>Renders every Teams page through the real app.</summary>
/// <remarks>
/// Failures render as a 200 with degraded content: unbound tags ship as markup, a mis-bound key renders as its name,
/// and only Spanish proves the satellites ship. Five keys stay in SharedResource, so the sweep covers carved and shared
/// prefixes. The fixture is the dev personas only: <c>CachingTeamService</c> warms at startup, so a direct context seed
/// would be invisible anyway.
/// </remarks>
public class TeamsPageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private static readonly string[] CarvedPrefixes =
    [
        "Teams_", "TeamDetail_", "TeamAdmin_", "AdminTeams_", "MyTeams_", "Roster_",
        "JoinTeam_", "Team_", "AdminCreateTeam_", "AdminEditTeam_",
        "EditTeamPage_",
    ];

    private static (string Url, string Copy)[] Pages =>
    [
        ("/Teams", "My Teams"),                    // MyTeams_Title, on the directory's nav strip
        ("/Teams/My", "My Teams"),                 // MyTeams_Title
        ("/Teams/Summary", "Teams Summary"),       // Shell-era literal, not a carved key
        ("/Teams/Create", "Create Team"),          // AdminCreateTeam_Title
    ];

    [HumansFact(Timeout = 120000)]
    public async Task Roster_NoOldRoles_RedirectsToRoles()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var response = await Client.GetAsync("/Teams/Roster", ct);

        response.StatusCode.Should().Be(HttpStatusCode.Found);
        response.Headers.Location?.OriginalString.Should().Be("/Roles");
    }

    [HumansFact(Timeout = 180000)]
    public async Task TeamsPages_Render_NoRawKeys()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        foreach (var (url, copy) in Pages)
        {
            var response = await Client.GetAsync(url, ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} must render");

            var html = await response.Content.ReadAsStringAsync(ct);
            html.Should().Contain(copy, $"GET {url} must render its own copy");

            // ReSharper can rewrite <vc:name> to <name-view-component>, which also renders inert.
            html.Should().NotContain("-view-component", $"GET {url} has a rewritten vc tag");

            foreach (var prefix in CarvedPrefixes)
            {
                html.Should().NotContain(prefix, $"GET {url} rendered a raw {prefix}* resource key");
            }

            // Shared keys the section still reads through SharedLocalizer.
            html.Should().NotContain("Common_", $"GET {url} rendered a raw shared key");
        }
    }

    [HumansFact(Timeout = 120000)]
    public async Task Directory_Renders_AccessMatrixTagHelper()
    {
        // An unbound <vc:> ships as inert markup, so the emitted modal id is the proof, not the 200.
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var html = await (await Client.GetAsync("/Teams", ct)).Content.ReadAsStringAsync(ct);

        html.Should().Contain("sectionHelp-Teams", "the access-matrix widget must bind and render from a section view");
    }

    [HumansFact(Timeout = 120000)]
    public async Task TeamsAdmin_Volunteer_IsDenied()
    {
        // Cookie auth redirects an authenticated-but-unauthorized request to AccessDeniedPath: a 302, not a 403.
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        foreach (var url in new[] { "/Teams/Summary", "/Teams/Create" })
        {
            var response = await Client.GetAsync(url, ct);
            response.StatusCode.Should().Be(HttpStatusCode.Found, $"GET {url} must be gated");
            response.Headers.Location?.AbsolutePath.Should().Be("/Account/AccessDenied",
                because: $"GET {url} must be denied, not sent to sign in");
        }
    }

    [HumansFact(Timeout = 120000)]
    public async Task Directory_Spanish_UsesSatelliteAssemblies()
    {
        // The neutral set is embedded in the main assembly and fallback is silent, so only Spanish proves the
        // satellites. HtmlEncoder escapes non-ASCII, so the checks stay on ASCII runs.
        var ct = Xunit.TestContext.Current.CancellationToken;
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        // Accept-Language doesn't reach a signed-in user: the PreferredLanguage provider short-circuits the chain. Switch
        // the way the UI does.
        var switcherPage = await (await Client.GetAsync("/Teams", ct)).Content.ReadAsStringAsync(ct);
        var token = ExtractAntiForgeryToken(switcherPage);
        token.Should().NotBeNullOrEmpty();
        await Client.PostAsync("/Language/SetLanguage", new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", token),
                new KeyValuePair<string, string>("culture", "es"),
            ]), ct);

        var response = await Client.GetAsync("/Teams", ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync(ct);

        html.Should().Contain("Mis equipos");   // MyTeams_Title
        html.Should().NotContain(">My Teams<");
    }

    private static string? ExtractAntiForgeryToken(string html)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            html,
            "name=\"__RequestVerificationToken\"[^>]{0,200}value=\"(?<token>[^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.ExplicitCapture,
            TimeSpan.FromSeconds(2));
        return match.Success ? match.Groups["token"].Value : null;
    }
}
