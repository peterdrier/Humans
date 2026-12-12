using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Humans.Backdoor.OAuth;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using BackdoorSection = Humans.Backdoor.Section;

namespace Humans.Integration.Tests.Controllers;

public sealed class BackdoorPlanningMcpTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 60000)]
    public async Task FindTools_Admin_DiscoversPlanningTools()
    {
        await Factory.SeedActiveEventAsync();
        await using var client = await ConnectAsync(DevPersona.Admin);

        // A fresh database has system teams only. The first department gives both planners a target.
        var initial = Text(await client.CallToolAsync("find_tools"));
        initial.Should().Contain("| team_manage | write |").And.NotContain("| role_manage |").And.NotContain("| shift_manage |");
        await RunAsync(client, "write", "team_manage", new { action = "add", name = "First Department" });
        var found = Text(await client.CallToolAsync("find_tools"));

        foreach (var tool in new[] { "teams", "roles", "shifts" })
            found.Should().Contain($"| {tool} | read |");
        foreach (var tool in new[] { "team_manage", "role_manage", "shift_manage" })
        {
            found.Should().Contain($"| {tool} | write |");
            var described = Text(await CallAsync(client, "describe_tool", tool));
            described.Should().StartWith($"**{tool}** (write):").And.Contain("| action |");
        }
    }

    [HumansFact(Timeout = 60000)]
    public async Task FindTools_Volunteer_HidesManagementTools()
    {
        await using var client = await ConnectAsync(DevPersona.Volunteer);

        var found = Text(await client.CallToolAsync("find_tools"));

        foreach (var tool in new[] { "teams", "roles", "shifts" })
        {
            found.Should().Contain($"| {tool} | read |");
            Text(await CallAsync(client, "describe_tool", tool)).Should().StartWith($"**{tool}** (read):");
        }
        foreach (var tool in new[] { "team_manage", "role_manage", "shift_manage" })
        {
            found.Should().NotContain($"| {tool} |");
            foreach (var gateway in new[] { "describe_tool", "write" })
            {
                var forbiddenCall = () => CallAsync(client, gateway, tool);
                var missingCall = () => CallAsync(client, gateway, "missing_planning_tool");
                var forbidden = (await forbiddenCall.Should().ThrowAsync<McpProtocolException>()).Which;
                var missing = (await missingCall.Should().ThrowAsync<McpProtocolException>()).Which;
                forbidden.ErrorCode.Should().Be(missing.ErrorCode);
                forbidden.Message.Replace(tool, "missing_planning_tool", StringComparison.Ordinal)
                    .Should().Be(missing.Message);
            }
        }
    }

    [HumansFact(Timeout = 60000)]
    public async Task Write_PlanningDrafts_ReadsBackChanges()
    {
        await Factory.SeedActiveEventAsync();
        await using var client = await ConnectAsync(DevPersona.Admin);

        static Guid Id(string response, string key) =>
            Guid.Parse(response.Split('\n').Single(line => line.StartsWith(key + ": ", StringComparison.OrdinalIgnoreCase))[(key.Length + 2)..]);

        var team = Id(await RunAsync(client, "write", "team_manage", new { action = "add", name = "Planning Workshop" }), "id");
        await RunAsync(client, "write", "team_manage", new { action = "page", team, content = "Welcome aboard" });
        (await RunAsync(client, "read", "teams", new { team })).Should().Contain("Welcome aboard");

        var id = Id(await RunAsync(client, "write", "role_manage", new
        {
            action = "add",
            owner = team,
            name = "Greeter",
            slots = 2,
            hours = "12",
            hidden = true,
        }), "id");
        await RunAsync(client, "write", "role_manage", new { action = "edit", id, description = "Welcome arrivals" });
        (await RunAsync(client, "read", "roles", new { id })).Should().Contain("Welcome arrivals").And.Contain("hours: 12");

        var rota = Id(await RunAsync(client, "write", "shift_manage", new { action = "add_rota", team, name = "Arrivals" }), "rota");
        var date = $"{HumansWebApplicationFactory.ActiveEventYear}-07-01";
        var shift = Id(await RunAsync(client, "write", "shift_manage", new
        {
            action = "add_shift",
            team,
            rota,
            date,
            start = "09:00",
            hours = 4,
            min = 1,
            max = 2,
        }), "shift");
        await RunAsync(client, "write", "shift_manage", new { action = "edit_shift", team, rota, shift, description = "Bring a hat" });
        (await RunAsync(client, "read", "shifts", new { team, rota })).Should().Contain("Bring a hat").And.Contain("09:00");

        var end = $"{HumansWebApplicationFactory.ActiveEventYear}-07-03";
        Task<string> GenerateAsync(string action) => RunAsync(client, "write", "shift_manage",
            new { action, team, rota, date, end, start = "14:00", hours = 2, min = 1, max = 4 });
        (await GenerateAsync("preview")).Should().Contain("Would create 3");
        (await RunAsync(client, "read", "shifts", new { team, rota })).Should().NotContain("14:00");
        await GenerateAsync("generate");
        var generated = await RunAsync(client, "read", "shifts", new { team, rota });
        generated.Split('\n').Count(row => row.Contains("14:00", StringComparison.Ordinal)).Should().Be(3);
    }

    private static async Task<string> RunAsync(McpClient client, string gateway, string tool, object args)
    {
        var result = await client.CallToolAsync(gateway, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tool"] = tool,
            ["args"] = args,
        });
        var text = Text(result);
        result.IsError.Should().NotBeTrue("{0} should succeed but returned {1}", tool, text);
        return text;
    }

    private async Task<McpClient> ConnectAsync(DevPersona persona)
    {
        using var browser = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });
        await Factory.SignInAsFullyOnboardedAsync(browser, persona);
        var token = await SignInAsync(browser);

        // The MCP transport has no browser session: only the issued bearer token identifies its caller.
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(browser.BaseAddress!, BackdoorSection.McpPath),
            AdditionalHeaders = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Authorization"] = $"Bearer {token}",
            },
        }, Factory.CreateClient(), loggerFactory: null, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, new McpClientOptions
        {
            DiscoverProbeTimeout = Timeout.InfiniteTimeSpan,
        });
    }

    private static async Task<string> SignInAsync(HttpClient browser)
    {
        var oauthClient = BackdoorOAuthClients.ClaudeTypedId;
        var verifier = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var parameters = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["client_id"] = oauthClient.ClientId,
            ["redirect_uri"] = oauthClient.RedirectUris[0],
            ["response_type"] = "code",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["scope"] = "claudeai",
            ["state"] = "planning-test",
            ["resource"] = new Uri(browser.BaseAddress!, BackdoorSection.McpPath).ToString(),
        };
        var page = await browser.GetAsync(QueryHelpers.AddQueryString("/" + BackdoorSection.AuthorizePath, parameters));
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await page.Content.ReadAsStringAsync();
        var antiforgery = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]{0,200}value=\"(?<token>[^\"]+)\"",
            RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(2)).Groups["token"].Value;
        antiforgery.Should().NotBeEmpty();
        var approval = parameters.Select(p => new KeyValuePair<string, string>(p.Key, p.Value!))
            .Append(new("decision", "allow"))
            .Append(new("__RequestVerificationToken", antiforgery));
        var allowed = await browser.PostAsync("/" + BackdoorSection.AuthorizePath, new FormUrlEncodedContent(approval));
        allowed.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var code = QueryHelpers.ParseQuery(allowed.Headers.Location!.Query)["code"].ToString();
        code.Should().NotBeEmpty();
        var exchange = await browser.PostAsync("/" + BackdoorSection.TokenPath, new FormUrlEncodedContent(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = oauthClient.RedirectUris[0],
                ["client_id"] = oauthClient.ClientId,
                ["code_verifier"] = verifier,
            }));
        exchange.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await exchange.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("access_token").GetString()!;
    }

    private static Task<CallToolResult> CallAsync(McpClient client, string gateway, string tool) =>
        client.CallToolAsync(gateway, new Dictionary<string, object?>(StringComparer.Ordinal) { ["tool"] = tool }).AsTask();

    private static string Text(CallToolResult result) => result.Content.OfType<TextContentBlock>().Single().Text;
}