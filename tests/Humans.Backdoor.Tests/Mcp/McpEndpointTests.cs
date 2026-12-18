using Microsoft.Extensions.Caching.Memory;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Extensions;
using System.ComponentModel;
using Xunit;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Backdoor.Authentication;
using Humans.Backdoor.Controllers;
using Humans.Backdoor.Data;
using Humans.Backdoor.OAuth;
using Humans.Backdoor.Services;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using NodaTime;
using NSubstitute;
using OpenIddict.Server.AspNetCore;

namespace Humans.Backdoor.Tests.Mcp;

/// <summary>
/// A real host with the shipped registration and mapping (<see cref="Section.AddMcp"/>, <see cref="Section.MapMcp"/>),
/// the approval page, a signed-in browser session as the default scheme, and the SDK's own client. Only the OAuth
/// tables are swapped for lists.
/// </summary>
public sealed class McpEndpointTests : IAsyncDisposable
{
    private const string AdminKey = "admin-key";
    private const string TasksKey = "tasks-key";

    private readonly Guid _admin = Guid.NewGuid();
    private readonly Guid _tasksManager = Guid.NewGuid();
    private readonly IBackdoorApiKeyService _keys = Substitute.For<IBackdoorApiKeyService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly InMemoryOAuthRepository _oauth = new();
    private WebApplication? _app;

    public McpEndpointTests()
    {
        _keys.ResolveOwnerAsync(AdminKey, Arg.Any<CancellationToken>()).Returns(new BackdoorKeyOwner(_admin, []));
        _keys.ResolveOwnerAsync(TasksKey, Arg.Any<CancellationToken>()).Returns(new BackdoorKeyOwner(_tasksManager, []));
        _keys.MayConnectAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _keys.AdmitsAsync(_admin, BackdoorScope.AdminAndBoard, Arg.Any<CancellationToken>()).Returns(true);
        _keys.AdmitsAsync(_tasksManager, BackdoorScope.Tasks, Arg.Any<CancellationToken>()).Returns(true);
    }

    [HumansFact]
    public async Task AddMcp_HidesSchemeFromBrowserSignIn()
    {
        await StartAsync();
        var schemes = _app!.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        var mcp = await schemes.GetSchemeAsync(McpAuthenticationDefaults.AuthenticationScheme);

        mcp.Should().NotBeNull();
        mcp!.DisplayName.Should().BeNullOrEmpty("Identity offers every named scheme as an external login");
    }

    [HumansFact]
    public async Task Get_BrowserAcceptingHtml_ShowsInstructionsPageWithAddress()
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");

        var response = await http.GetAsync(new Uri(baseUri, Section.McpPath));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync()).Should().Contain(new Uri(baseUri, Section.McpPath).ToString());
    }

    [HumansTheory]
    [InlineData("text/event-stream")]
    [InlineData("application/json")]
    [InlineData("*/*")]
    public async Task Get_NonHtmlAccept_ShowsNoInstructionsPage(string accept)
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Accept.ParseAdd(accept);

        var response = await http.GetAsync(new Uri(baseUri, Section.McpPath));

        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html");
    }

    [HumansFact]
    public void McpAddressPage_IsOpenToAnonymousVisitors()
    {
        typeof(BackdoorController).GetMethod(nameof(BackdoorController.McpAddress))!
            .GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>().Should().NotBeNull();
    }

    [HumansFact]
    public async Task Post_BrowserSessionWithoutKey_Returns401()
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient();
        using var body = new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");

        var response = await http.PostAsync(new Uri(baseUri, Section.McpPath), body);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [HumansFact]
    public async Task Read_HelloAsAdminKey_ReturnsOwnerSignedIn()
    {
        _users.GetUserInfoAsync(_admin, Arg.Any<CancellationToken>()).Returns(UserFixtures.MakeUserInfo(_admin, displayName: "Peter"));
        await using var client = await ConnectAsync(AdminKey);

        var hello = Lines(await ReadAsync(client, "hello"));

        hello["userId"].Should().Be(_admin.ToString());
        hello["name"].Should().Be("Peter");
        hello["signedInWith"].Should().Be("API key");
        hello["server"].Should().StartWith("http://");
        hello["environment"].Should().NotBeNullOrEmpty();
    }

    [HumansFact]
    public async Task ListTools_AnyCaller_ShowsGatewayOnly()
    {
        await using var client = await ConnectAsync(AdminKey, extraTool: true);

        var tools = await client.ListToolsAsync();

        tools.Select(t => t.Name).Should().BeEquivalentTo("find_tools", "describe_tool", "read", "write");
    }

    [HumansFact]
    public async Task Initialize_Instructions_PointToFindTools()
    {
        await using var client = await ConnectAsync(TasksKey);

        client.ServerInstructions.Should().Contain("find_tools");
    }

    [HumansFact]
    public async Task CallTool_InnerNameDirectly_AnswersAsUnknown()
    {
        await using var client = await ConnectAsync(AdminKey);

        var hello = await RefusalAsync(() => client.CallToolAsync("hello").AsTask());
        var missing = await RefusalAsync(() => client.CallToolAsync("nope").AsTask());

        Same(hello, "hello", missing, "nope");
    }

    [HumansFact]
    public async Task FindTools_OwnerOutsideToolScope_HidesTool()
    {
        await using var client = await ConnectAsync(TasksKey);

        (await FindAsync(client)).Should().NotContain("hello");
    }

    [HumansFact]
    public async Task FindTools_AdminKey_ListsHelloAsRead()
    {
        await using var client = await ConnectAsync(AdminKey);

        (await FindAsync(client, "connection")).Should().Contain("| hello | read |");
    }

    [HumansFact]
    public async Task FindTools_ToolWithoutScope_HiddenFromAdmin()
    {
        await using var client = await ConnectAsync(AdminKey, extraTool: true);

        (await FindAsync(client)).Should().NotContain("unscoped");
    }

    [HumansFact]
    public async Task FindTools_PolicyNotMet_HidesTool()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        (await FindAsync(client)).Should().Contain("| whoami | read |").And.Contain("| echo | write |").And.NotContain("admin_only");
    }

    [HumansFact]
    public async Task DescribeTool_ForbiddenTool_AnswersAsUnknown()
    {
        await using var client = await ConnectAsync(TasksKey);

        var hello = await RefusalAsync(() => CallAsync(client, "describe_tool", ("tool", "hello")));
        var missing = await RefusalAsync(() => CallAsync(client, "describe_tool", ("tool", "nope")));

        Same(hello, "hello", missing, "nope");
    }

    [HumansFact]
    public async Task DescribeTool_Admitted_ListsArguments()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var text = ResultText(await CallAsync(client, "describe_tool", ("tool", "echo")));

        text.Should().StartWith("**echo** (write): Any member.").And.Contain("| text | string | yes | What to echo. |");
    }

    [HumansFact]
    public async Task Read_OwnerOutsideToolScope_AnswersAsUnknown()
    {
        await using var client = await ConnectAsync(TasksKey);

        var hello = await RefusalAsync(() => ReadAsync(client, "hello"));
        var missing = await RefusalAsync(() => ReadAsync(client, "nope"));

        Same(hello, "hello", missing, "nope");
    }

    [HumansFact]
    public async Task Read_AuthorizeLabel_RunsAsKeyOwnerNotBrowser()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var result = await ReadAsync(client, "whoami");

        result.IsError.Should().NotBe(true);
        ResultText(result).Should().Be(_tasksManager.ToString());
    }

    [HumansFact]
    public async Task Read_CallerViaKey_ReturnsKeyOwner()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var result = await ReadAsync(client, "caller");

        ResultText(result).Should().Be(_tasksManager.ToString());
    }

    [HumansFact]
    public async Task Read_CallerViaSignInToken_ReturnsOwner()
    {
        var baseUri = await StartAsync(extraTool: true);
        var tokens = await SignInAsync(baseUri);
        await using var client = await ConnectWithTokenAsync(baseUri, tokens.AccessToken);

        var result = await ReadAsync(client, "caller");

        ResultText(result).Should().Be(BrowserSession.UserId.ToString());
    }

    [HumansFact]
    public async Task Read_ServiceDeniesAccess_AnswersProtocolError()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var refused = await RefusalAsync(() => ReadAsync(client, "denied"));

        refused.ErrorCode.Should().Be(McpErrorCode.InvalidRequest);
        refused.Message.Should().Contain("Not yours.");
    }

    [HumansFact]
    public async Task Write_PolicyNotMet_AnswersAsUnknown()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var admin = await RefusalAsync(() => CallAsync(client, "write", ("tool", "admin_only")));
        var missing = await RefusalAsync(() => CallAsync(client, "write", ("tool", "nope")));

        Same(admin, "admin_only", missing, "nope");
    }

    [HumansFact]
    public async Task Write_ToolWithoutScope_AnswersAsUnknown()
    {
        await using var client = await ConnectAsync(AdminKey, extraTool: true);

        var unscoped = await RefusalAsync(() => CallAsync(client, "write", ("tool", "unscoped")));
        var missing = await RefusalAsync(() => CallAsync(client, "write", ("tool", "nope")));

        Same(unscoped, "unscoped", missing, "nope");
    }

    [HumansFact]
    public async Task Read_WriteTool_Refused()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var call = () => CallAsync(client, "read", ("tool", "echo"), ("args", Args("hi")));

        (await call.Should().ThrowAsync<McpProtocolException>()).WithMessage("*run it with write*");
    }

    [HumansFact]
    public async Task Write_ReadTool_Refused()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var call = () => CallAsync(client, "write", ("tool", "whoami"));

        (await call.Should().ThrowAsync<McpProtocolException>()).WithMessage("*run it with read*");
    }

    [HumansFact]
    public async Task Read_MissingRequiredArgument_AnswersInvalidParams()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var refused = await RefusalAsync(() => ReadAsync(client, "lookup"));

        refused.ErrorCode.Should().Be(McpErrorCode.InvalidParams);
        refused.Message.Should().Contain("id");
    }

    [HumansFact]
    public async Task Write_MissingRequiredArgument_AnswersInvalidParams()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var refused = await RefusalAsync(() => CallAsync(client, "write", ("tool", "echo"),
            ("args", new Dictionary<string, object?>(StringComparer.Ordinal) { ["other"] = "hi" })));

        refused.ErrorCode.Should().Be(McpErrorCode.InvalidParams);
        refused.Message.Should().Contain("text");
    }

    [HumansFact]
    public async Task Write_Records_ReturnsMarkdownTable()
    {
        await using var client = await ConnectAsync(TasksKey, extraTool: true);

        var result = await CallAsync(client, "write", ("tool", "echo"), ("args", Args("a|b")));

        ResultText(result).Should().Be("| text | length |\n| --- | --- |\n| a\\|b | 3 |");
    }

    [HumansFact]
    public async Task Post_NoCredentials_PointsToResourceMetadata()
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient();

        var response = await PostToolsListAsync(http, baseUri);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var challenge = response.Headers.WwwAuthenticate.ToString();
        challenge.Should().Contain("resource_metadata=");
        var metadata = await http.GetFromJsonAsync<JsonElement>(
            new Uri(baseUri, "/.well-known/oauth-protected-resource"));
        metadata.GetProperty("resource").GetString().Should().Be(new Uri(baseUri, Section.McpPath).ToString());
        metadata.GetProperty("authorization_servers")[0].GetString().Should().StartWith(baseUri.ToString().TrimEnd('/'));
    }

    [HumansFact]
    public async Task Discovery_AuthorizationServer_AdvertisesClaudeMetadataClient()
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient();

        var metadata = await http.GetFromJsonAsync<JsonElement>(
            new Uri(baseUri, "/.well-known/oauth-authorization-server"));

        metadata.GetProperty("client_id_metadata_document_supported").GetBoolean().Should().BeTrue();
        metadata.GetProperty("token_endpoint_auth_methods_supported").EnumerateArray()
            .Select(m => m.GetString()).Should().Contain("none");
    }

    [HumansFact]
    public async Task SignIn_Approved_HelloSaysSignInWithHumans()
    {
        _keys.AdmitsAsync(BrowserSession.UserId, BackdoorScope.AdminAndBoard, Arg.Any<CancellationToken>()).Returns(true);
        var baseUri = await StartAsync();

        var tokens = await SignInAsync(baseUri);
        await using var client = await ConnectWithTokenAsync(baseUri, tokens.AccessToken);
        var hello = Lines(await ReadAsync(client, "hello"));

        hello["userId"].Should().Be(BrowserSession.UserId.ToString());
        hello["signedInWith"].Should().Be("Sign in with Humans");
    }

    [HumansFact]
    public async Task SignIn_MetadataClientOnAnyLoopbackPort_GetsTokens()
    {
        var baseUri = await StartAsync();
        var desktop = new BackdoorOAuthClient(
            "https://tools.example/oauth/client", "tools.example", ["http://127.0.0.1/callback"]);
        _app!.Services.GetRequiredService<IMemoryCache>()
            .Set(BackdoorClientMetadataReader.CacheKey(desktop.ClientId), desktop);

        var tokens = await SignInAsync(baseUri, desktop, "http://127.0.0.1:53111/callback");

        tokens.AccessToken.Should().NotBeEmpty();
    }

    [HumansFact]
    public async Task Revoke_Connection_TokensRefused()
    {
        var baseUri = await StartAsync();
        var tokens = await SignInAsync(baseUri);

        _users.GetUserInfoAsync(BrowserSession.UserId, Arg.Any<CancellationToken>())
            .Returns(UserFixtures.MakeUserInfo(BrowserSession.UserId));
        var connections = _app!.Services.CreateScope().ServiceProvider.GetRequiredService<IBackdoorConnectionService>();
        var viewer = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, BrowserSession.UserId.ToString())], BrowserSession.SchemeName));
        var request = _app.Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        request.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = viewer };
        var connection = (await connections.ListAsync()).Single();
        (await connections.RevokeAsync(connection.Id)).Should().BeTrue();
        request.HttpContext = null;

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        (await PostToolsListAsync(http, baseUri)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var refresh = await http.PostAsync(new Uri(baseUri, "/" + Section.TokenPath), new FormUrlEncodedContent(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = tokens.RefreshToken,
                ["client_id"] = BackdoorOAuthClients.ClaudeTypedId.ClientId,
            }));
        refresh.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [HumansFact]
    public async Task Post_BothCredentials_Returns401()
    {
        var baseUri = await StartAsync();
        var tokens = await SignInAsync(baseUri);
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        http.DefaultRequestHeaders.Add(BackdoorApiKeyHandler.HeaderName, AdminKey);

        var response = await PostToolsListAsync(http, baseUri);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [HumansFact]
    public async Task Decide_DenyWithReplayedAllow_Refused()
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new() });
        var authorize = AuthorizeUri(baseUri, Challenge(NewVerifier()));
        var html = await (await http.GetAsync(authorize)).Content.ReadAsStringAsync();
        var antiforgery = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(?<token>[^\"]+)\"", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)).Groups["token"].Value;
        var form = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorize.Query)
            .Select(p => new KeyValuePair<string, string>(p.Key, p.Value.ToString()))
            .Append(new("decision", "allow"))
            .Append(new("decision", "deny"))
            .Append(new("__RequestVerificationToken", antiforgery));

        var response = await http.PostAsync(new Uri(baseUri, "/" + Section.AuthorizePath), new FormUrlEncodedContent(form));

        response.Headers.Location!.Query.Should().Contain("error=access_denied");
        (await _oauth.GetConnectionsAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Decide_Deny_Refused()
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new() });
        var authorize = AuthorizeUri(baseUri, Challenge(NewVerifier()));
        var html = await (await http.GetAsync(authorize)).Content.ReadAsStringAsync();
        var antiforgery = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(?<token>[^\"]+)\"", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)).Groups["token"].Value;
        var form = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorize.Query)
            .Select(p => new KeyValuePair<string, string>(p.Key, p.Value.ToString()))
            .Append(new("decision", "deny"))
            .Append(new("__RequestVerificationToken", antiforgery));

        var response = await http.PostAsync(new Uri(baseUri, "/" + Section.AuthorizePath), new FormUrlEncodedContent(form));

        response.Headers.Location!.Query.Should().Contain("error=access_denied");
        (await _oauth.GetConnectionsAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Authorize_OtherResource_Refused()
    {
        var baseUri = await StartAsync();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        var response = await http.GetAsync(
            AuthorizeUri(baseUri, Challenge(NewVerifier()), "https://elsewhere.example/mcp"));

        response.Headers.Location!.Query.Should().Contain("error=invalid_target");
        (await _oauth.GetConnectionsAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Authorize_PersonNoScopeAdmits_Forbidden()
    {
        _keys.MayConnectAsync(BrowserSession.UserId, Arg.Any<CancellationToken>()).Returns(false);
        var baseUri = await StartAsync();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        var response = await http.GetAsync(AuthorizeUri(baseUri, Challenge(NewVerifier())));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _oauth.GetConnectionsAsync()).Should().BeEmpty();
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }

    // The default 5 s server/discover probe can time out on a slow CI runner, and the SDK's
    // initialize fallback then sends a stale MCP-Protocol-Version header.
    private static McpClientOptions ProbeWithoutTimeout => new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan };

    private static string ResultText(ModelContextProtocol.Protocol.CallToolResult result) =>
        result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text;

    private static Dictionary<string, string> Lines(ModelContextProtocol.Protocol.CallToolResult result) =>
        ResultText(result).Split('\n').Select(l => l.Split(": ", 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    private static Dictionary<string, object?> Args(string text) => new(StringComparer.Ordinal) { ["text"] = text };

    private static Task<ModelContextProtocol.Protocol.CallToolResult> CallAsync(
        McpClient client, string tool, params (string Name, object? Value)[] args) =>
        client.CallToolAsync(tool, args.ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal)).AsTask();

    private static Task<ModelContextProtocol.Protocol.CallToolResult> ReadAsync(McpClient client, string tool) =>
        CallAsync(client, "read", ("tool", tool));

    private static async Task<string> FindAsync(McpClient client, string? query = null) =>
        ResultText(await CallAsync(client, "find_tools", ("query", query)));

    private static async Task<McpProtocolException> RefusalAsync(Func<Task> call) =>
        (await call.Should().ThrowAsync<McpProtocolException>()).Which;

    /// <summary>A refusal must not tell an existing tool from a missing one.</summary>
    private static void Same(McpProtocolException refused, string tool, McpProtocolException unknown, string missing)
    {
        refused.ErrorCode.Should().Be(unknown.ErrorCode);
        refused.Message.Replace(tool, missing, StringComparison.Ordinal).Should().Be(unknown.Message);
    }

    private async Task<McpClient> ConnectAsync(string key, bool extraTool = false)
    {
        var baseUri = await StartAsync(extraTool);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(baseUri, Section.McpPath),
            AdditionalHeaders = new Dictionary<string, string>(StringComparer.Ordinal) { [BackdoorApiKeyHandler.HeaderName] = key },
        });
        return await McpClient.CreateAsync(transport, ProbeWithoutTimeout);
    }

    private async Task<Uri> StartAsync(bool extraTool = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(BrowserSession.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, BrowserSession>(BrowserSession.SchemeName, null);
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(PolicyNames.AdminOnly, policy => policy.RequireRole(RoleNames.Admin));
            options.AddPolicy(PolicyNames.BoardOrAdmin, policy => policy.RequireRole(RoleNames.Admin, RoleNames.Board));
        });
        builder.Services.AddSingleton(_keys).AddSingleton(_users);
        builder.Services.AddSingleton<IBackdoorOAuthRepository>(_oauth);
        builder.Services.AddSingleton<IClock>(NodaTime.SystemClock.Instance);
        builder.Services.AddSingleton<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton(Substitute.For<INotificationEmitter>());
        builder.Services.AddSingleton(Substitute.For<IAuditLogService>());
        builder.Services.AddSingleton(Substitute.For<ISystemRoleService>());
        builder.Services.AddLocalization();
        builder.Services.AddControllersWithViews()
            .AddApplicationPart(typeof(Section).Assembly)
            .ConfigureApplicationPartManager(parts => parts.FeatureProviders.Add(new ApprovalPageOnly()));
        var mcp = Section.AddMcp(builder.Services);
        if (extraTool)
            mcp.WithTools<UnscopedTool>().WithTools<MemberTool>().WithTools<AdminTool>();

        // The test host serves plain HTTP; production sits behind TLS.
        builder.Services.Configure<OpenIddictServerAspNetCoreOptions>(o => o.DisableTransportSecurityRequirement = true);

        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        Section.MapMcp(_app);
        await _app.StartAsync();
        return new Uri(_app.Urls.Single());
    }

    private sealed record Tokens(string AccessToken, string RefreshToken);

    /// <summary>The Claude app's side of "Sign in with Humans": approval page, Allow, then the code for tokens.</summary>
    private static async Task<Tokens> SignInAsync(Uri baseUri, BackdoorOAuthClient? client = null, string? redirectUri = null)
    {
        client ??= BackdoorOAuthClients.ClaudeTypedId;
        redirectUri ??= client.RedirectUris[0];
        var verifier = NewVerifier();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new() });

        var authorize = AuthorizeUri(baseUri, Challenge(verifier), client: client, redirectUri: redirectUri);
        var page = await http.GetAsync(authorize);
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await page.Content.ReadAsStringAsync();
        var antiforgery = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"(?<token>[^\"]+)\"", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)).Groups["token"].Value;

        var form = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorize.Query)
            .ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
        form["decision"] = "allow";
        form["__RequestVerificationToken"] = antiforgery;
        var allowed = await http.PostAsync(new Uri(baseUri, "/" + Section.AuthorizePath), new FormUrlEncodedContent(form));
        allowed.StatusCode.Should().Be(HttpStatusCode.Redirect);
        allowed.Headers.Location!.ToString().Should().StartWith(redirectUri);
        var code = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(allowed.Headers.Location.Query)["code"].ToString();

        var exchange = await http.PostAsync(new Uri(baseUri, "/" + Section.TokenPath), new FormUrlEncodedContent(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["client_id"] = client.ClientId,
                ["code_verifier"] = verifier,
            }));
        var body = await exchange.Content.ReadFromJsonAsync<JsonElement>();
        exchange.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        return new Tokens(body.GetProperty("access_token").GetString()!, body.GetProperty("refresh_token").GetString()!);
    }

    private static Uri AuthorizeUri(
        Uri baseUri, string challenge, string? resource = null, BackdoorOAuthClient? client = null, string? redirectUri = null) =>
        new(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
            new Uri(baseUri, "/" + Section.AuthorizePath).ToString(),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["client_id"] = (client ?? BackdoorOAuthClients.ClaudeTypedId).ClientId,
                ["redirect_uri"] = redirectUri ?? (client ?? BackdoorOAuthClients.ClaudeTypedId).RedirectUris[0],
                ["response_type"] = "code",
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
                ["state"] = "state-1",
                ["scope"] = "claudeai",
                ["resource"] = resource ?? new Uri(baseUri, Section.McpPath).ToString(),
            }));

    private static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    private static async Task<McpClient> ConnectWithTokenAsync(Uri baseUri, string accessToken)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(baseUri, Section.McpPath),
            AdditionalHeaders = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = $"Bearer {accessToken}" },
        });
        return await McpClient.CreateAsync(transport, ProbeWithoutTimeout);
    }

    private static Task<HttpResponseMessage> PostToolsListAsync(HttpClient http, Uri baseUri)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, Section.McpPath))
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        return http.SendAsync(request);
    }

    /// <summary>Sections' controllers are internal, which MVC skips; the Shell adds them, this adds the one under test.</summary>
    private sealed class ApprovalPageOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Add(typeof(BackdoorOAuthController).GetTypeInfo());
            feature.Controllers.Add(typeof(BackdoorController).GetTypeInfo());
        }
    }

    /// <summary>Stands in for the Identity cookie: every request is signed in as one person.</summary>
    private sealed class BrowserSession(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Browser";

        public static readonly Guid UserId = Guid.NewGuid();

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], SchemeName)),
                SchemeName)));
    }

    [McpServerToolType]
    private sealed class UnscopedTool
    {
        [McpServerTool(Name = "unscoped"), Description("Declares no scope.")]
        public static string Run() => "should never run";
    }

    /// <summary>How another section's tool declares who may use it.</summary>
    [McpServerToolType]
    [Microsoft.AspNetCore.Authorization.Authorize]
    private sealed class MemberTool
    {
        [McpServerTool(Name = "whoami", ReadOnly = true), Description("Any member.")]
        public static string Run(RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> context) =>
            context.User!.GetUserId().ToString()!;

        [McpServerTool(Name = "caller", ReadOnly = true), Description("Any member.")]
        public static string Caller(ICurrentUserContext caller) => caller.UserId.ToString()!;

        [McpServerTool(Name = "denied", ReadOnly = true), Description("Any member.")]
        public static string Denied() => throw new AccessDeniedException("Not yours.");

        [McpServerTool(Name = "echo"), Description("Any member.")]
        public static IReadOnlyList<EchoRow> Echo([Description("What to echo.")] string text) => [new(text, text.Length)];

        [McpServerTool(Name = "lookup", ReadOnly = true), Description("Any member.")]
        public static string Lookup(string id) => id;
    }

    private sealed record EchoRow(string Text, int Length);

    [McpServerToolType]
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = PolicyNames.AdminOnly)]
    private sealed class AdminTool
    {
        [McpServerTool(Name = "admin_only"), Description("Admins.")]
        public static string Run() => "admin";
    }
}
