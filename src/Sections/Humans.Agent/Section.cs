using Humans.Agent.Authorization;
using Humans.Agent.Contracts;
using Humans.Agent.Data;
using Humans.Agent.Health;
using Humans.Agent.Jobs;
using Humans.Agent.Mcp;
using Humans.Agent.Services;
using Humans.Agent.Services.Preload;
using Humans.Agent.Services.Stores;
using Humans.Agent.ViewComponents;
using Humans.Base.Authorization;
using Humans.Base.Configuration;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Agent.Models;
using Humans.Base.Services;
using Humans.Gdpr.Contracts;
using Humans.Settings.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Agent.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Agent;

/// <summary>The help assistant. It calls the model through the LLMs section's <c>ILLMsService</c>.</summary>
public sealed class Section :
    SectionBase,
    ISectionAdminNav,
    ISectionAnnotations,
    ISectionChrome,
    ISectionConfiguration,
    ISectionHealthChecks,
    ISectionJobs,
    ISectionSettings
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [AgentSwitch.Enabled] = "bg-success",
            [AgentSwitch.Disabled] = "bg-secondary",
            [AgentStoreWarmth.Warm] = "bg-success",
            [AgentStoreWarmth.Cold] = "bg-warning text-dark",
        });

        services.AddSingleton<IAuditActionContributor, AgentAuditActions>();
        services.AddSectionDbContext<AgentDbContext>(sentinelTable: "agent_conversations");

        services.Configure<CommunityFaqSettings>(configuration.GetSection(CommunityFaqSettings.SectionName));

        services.AddSingleton<IAgentSettingsStore, AgentSettingsStore>();
        services.AddSingleton<IAgentRateLimitStore, AgentRateLimitStore>();

        services.AddScoped<IAgentRepository, AgentRepository>();
        services.AddScoped<AgentSettingsService>();
        services.AddScoped<IAgentSettingsService>(sp => sp.GetRequiredService<AgentSettingsService>());
        services.AddScoped<IAgentUserContextProvider, AgentUserContextProvider>();
        services.AddScoped<IAgentAdminStatusService, AgentAdminStatusService>();


        // Stateless readers over the shared IMemoryCache; IGuideContentSource is a singleton, so capturing it is safe.
        services.AddSingleton<AgentSectionDocReader>();
        services.AddSingleton<AgentFeatureSpecReader>();
        services.AddSingleton<GitHubCommunityFaqContentSource>();
        services.AddSingleton<CommunityFaqReader>(sp => new CommunityFaqReader(
            sp.GetRequiredService<GitHubCommunityFaqContentSource>(),
            sp.GetRequiredService<IMemoryCache>(),
            sp.GetRequiredService<ILogger<CommunityFaqReader>>()));
        services.AddSingleton<IAgentPreloadAugmentor, AgentPreloadAugmentor>();
        services.AddSingleton<IAgentPreloadCorpusBuilder, AgentPreloadCorpusBuilder>();
        services.AddSingleton<IAgentPromptAssembler, AgentPromptAssembler>();
        services.AddSingleton<IAgentDistressCheck, AgentDistressCheck>();

        services.AddScoped<IAgentToolDispatcher, AgentToolDispatcher>();
        services.AddScoped<AgentService>();
        services.AddScoped<IAgentService>(sp => sp.GetRequiredService<AgentService>());
        services.AddScoped<IAgentTranscriptRead>(sp => sp.GetRequiredService<AgentService>());
        services.AddMcpServer().WithTools<AgentConversationsTool>();
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<AgentService>());

        services.AddHostedService<AgentSettingsStoreWarmupHostedService>();
        services.AddHostedService<AgentPreloadWarmupHostedService>();

        services.AddScoped<IAuthorizationHandler, AgentRateLimitHandler>();

        services.AddScoped<AgentConversationRetentionJob>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<AdminAgentController>("Status", nameof(AdminAgentController.Status), "fa-solid fa-gauge-high", PolicyNames.BoardOrAdmin),
            AdminLink<AgentController>("History", nameof(AgentController.Conversations), "fa-solid fa-comments", PolicyNames.BoardOrAdmin),
        ]),
    ];

    IEnumerable<SectionAnnotation> ISectionAnnotations.Annotations() =>
        AgentSectionKeys.All.Select(key => new SectionAnnotation(
            key,
            "Agent doc key",
            $"{AgentSectionDocReader.SectionProjectFolder(key)}/{key}.md"));

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [
            new(ChromeSlots.BodyEnd, typeof(HelpWidgetViewComponent)),
            new(ChromeSlots.WidgetGallery, typeof(AgentGalleryViewComponent)),
        ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "CommunityFaq:Owner", "Community FAQ");
        configuration.GetOptionalSetting(registry, "CommunityFaq:Repository", "Community FAQ");
        configuration.GetOptionalSetting(registry, "CommunityFaq:Branch", "Community FAQ");
        configuration.GetOptionalSetting(registry, "CommunityFaq:AccessToken", "Community FAQ", isSensitive: true,
            setup: AgentCredentials.CommunityFaqToken);
    }

    void ISectionHealthChecks.AddHealthChecks(IHealthChecksBuilder builder, IConfiguration configuration)
    {
        builder.AddCheck<AgentDocsHealthCheck>("agent-grounding-docs");
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "agent-conversation-retention", typeof(AgentConversationRetentionJob), "20 3 * * *",
            "Deletes help-assistant conversations older than the retention set on the Agent admin page (90 days by default).");
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("agent", "Settings_TabAgent", typeof(AgentSettingsTabViewComponent), PolicyNames.AdminOnly),
    ];
}
