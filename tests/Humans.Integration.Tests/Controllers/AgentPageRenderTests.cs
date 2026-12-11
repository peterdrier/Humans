using System.Net;
using AwesomeAssertions;
using Humans.Agent.Data;
using Humans.Agent.Domain;
using Humans.Agent.Services;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Humans.Users.Contracts;
using Humans.Agent.Contracts;

namespace Humans.Integration.Tests.Controllers;

/// <summary>Renders every Agent page through the real app.</summary>
/// <remarks>
/// Failures render as a 200 with degraded content: unbound tags ship as markup, a mis-bound key renders as its name,
/// and an RCL asset can lose its <c>?v=</c> hash silently.
/// </remarks>
public class AgentPageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    /// <summary>Linked by Shell's <c>HelpWidget</c> and the section's <c>Conversation.cshtml</c> both.</summary>
    private const string AgentCssPath = "/_content/Humans.Agent/css/agent.css";

    private const string AgentWidgetJsPath = "/_content/Humans.Agent/js/agent/widget.js";

    [HumansFact(Timeout = 60000)]
    public async Task MyConversations_Renders_UsesOwnResourceSet()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        var response = await Client.GetAsync("/Agent/Conversations");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain("My conversations");      // Agent_HistoryTitle
        html.Should().Contain("No conversations yet.");  // Agent_HistoryEmpty
        html.Should().NotContain("Agent_",
            because: "an unresolved key renders as its own literal name and survives an "
                   + "English-only eyeball check of the page");
    }

    [HumansFact(Timeout = 60000)]
    public async Task MyConversations_Spanish_UsesSatelliteAssembly()
    {
        // Only Spanish proves the satellites shipped. Accept-Language doesn't reach a signed-in user, so set the
        // preference through IUserService, which also invalidates the cached UserInfo the culture provider reads.
        var userId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        await SetPreferredLanguageAsync(userId, "es");

        var response = await Client.GetAsync("/Agent/Conversations");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();

        // HtmlEncoder escapes non-ASCII, so the checks stay on ASCII runs.
        html.Should().Contain("Mis conversaciones");        // Agent_HistoryTitle
        html.Should().Contain("n no tienes conversaciones"); // Agent_HistoryEmpty ("Aún no…")
        html.Should().NotContain("No conversations yet.");
    }

    [HumansFact(Timeout = 60000)]
    public async Task ConversationTranscript_Renders_EveryCarvedKey()
    {
        var userId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        var conversationId = await SeedConversationAsync(userId);

        var response = await Client.GetAsync($"/Agent/Conversation/{conversationId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain("Conversation with the Assistant");         // Agent_ConversationTitle
        html.Should().Contain("<h4>Messages</h4>");                      // Agent_ConversationTranscript
        html.Should().Contain("What the Assistant knows about you");       // Agent_ContextCardSummary
        html.Should().Contain("Back to my conversations");                // Agent_ConversationBackToHistory
        html.Should().Contain("hello from the render test");
        html.Should().NotContain("Agent_");
    }

    [HumansFact(Timeout = 60000)]
    public async Task ConversationPage_Stylesheet_HasCacheHash()
    {
        // An RCL asset comes from the static-web-assets manifest; a file provider that can't see it emits the bare href
        // with no ?v= rather than failing.
        var userId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        var conversationId = await SeedConversationAsync(userId);

        var response = await Client.GetAsync($"/Agent/Conversation/{conversationId}");
        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain($"href=\"{AgentCssPath}?v=",
            because: "asp-append-version must still resolve the stylesheet after it moves");
    }

    [HumansFact(Timeout = 60000)]
    public async Task HelpWidget_AgentAssets_HaveCacheHash()
    {
        // HelpWidget links the stylesheet always and the script only when the agent is on.
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        await EnableAgentAsync();

        var response = await Client.GetAsync("/Agent/Conversations");
        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain("Assistant");                       // Agent_PanelTitle — widget is on
        html.Should().Contain($"href=\"{AgentCssPath}?v=");
        html.Should().Contain($"src=\"{AgentWidgetJsPath}?v=");
    }

    [HumansFact(Timeout = 60000)]
    public async Task StaticAssets_Served_FromOwnRCL()
    {

        foreach (var asset in new[] { AgentCssPath, AgentWidgetJsPath })
        {
            var response = await Client.GetAsync(asset);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {asset} must be served");
        }
    }

    [HumansFact(Timeout = 60000)]
    public async Task AdminAgentPages_Render_ReturnOk()
    {
        var userId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        var conversationId = await SeedConversationAsync(userId);

        var urls = new[]
        {
            "/Agent/Admin/Status",
            "/Agent/Conversations",
            $"/Agent/Conversations/{conversationId}",
        };

        // /Agent/Admin/Settings has no GET (the form lives at /Settings#agent). The Prompt page is left out: it fetches
        // every section guide from GitHub, so it would fail on network weather.

        foreach (var url in urls)
        {
            var response = await Client.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} must render");

            var html = await response.Content.ReadAsStringAsync();
            html.Should().NotContain("Agent_", $"GET {url} rendered a raw resource key");
        }
    }

    private async Task SetPreferredLanguageAsync(Guid userId, string culture)
    {
        using var scope = Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserWrite>();
        await users.SetPreferredLanguageAsync(userId, culture, CancellationToken.None);
    }

    private async Task EnableAgentAsync()
    {
        using var adminClient = Factory.CreateClient();
        var actorUserId = await Factory.SignInAsFullyOnboardedAsync(adminClient, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext =
            new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, actorUserId.ToString())], "test")),
            };
        var settings = scope.ServiceProvider.GetRequiredService<IAgentSettingsService>();
        await settings.UpdateAsync(s => s.Enabled = true, CancellationToken.None);
    }

    private async Task<Guid> SeedConversationAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();

        var startedAt = Instant.FromUtc(2026, 5, 1, 12, 0);
        var conversation = new AgentConversation
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            StartedAt = startedAt,
            LastMessageAt = startedAt,
            Locale = "en",
            MessageCount = 1,
        };
        db.AgentConversations.Add(conversation);
        db.AgentMessages.Add(new AgentMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            Role = AgentRole.User,
            Content = "hello from the render test",
            CreatedAt = startedAt,
            Model = "claude-sonnet-4-6",
        });
        await db.SaveChangesAsync(CancellationToken.None);
        return conversation.Id;
    }
}
