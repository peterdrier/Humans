using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Configuration;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.LLMs.Contracts;
using Humans.LLMs.Controllers;
using Humans.LLMs.Data;
using Humans.LLMs.Domain;
using Humans.LLMs.Jobs;
using Humans.LLMs.Services;
using Humans.LLMs.Services.Anthropic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

[assembly: Humans.Base.Demo.NoDemoStory("Calls come from the sections that call a model; demo hosts make none without an API key.")]

namespace Humans.LLMs;

/// <summary>
/// The language-model connector: the one Anthropic client, and a log of every call by caller, model, tokens and
/// outcome. No GDPR contributor: a call row holds no prompt and no user id.
/// </summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionConfiguration, ISectionHealthChecks, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSectionDbContext<LLMsDbContext>(sentinelTable: "llm_calls");
        services.Configure<AnthropicOptions>(configuration.GetSection(AnthropicOptions.SectionName));
        services.AddSingleton<IAnthropicClient, AnthropicClient>();

        services.AddScoped<ILLMsRepository, Repository>();
        services.AddScoped<LLMsService>();
        services.AddScoped<ILLMsService>(sp => sp.GetRequiredService<LLMsService>());
        services.AddScoped<ILLMsCallLogService>(sp => sp.GetRequiredService<LLMsService>());

        services.AddScoped<LLMCallsPruneJob>();
        services.AddSingleton<IAuditActionContributor, LLMsAuditActions>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [LLMCallOutcome.Succeeded] = "bg-success",
            [LLMCallOutcome.Refused] = "bg-warning text-dark",
            [LLMCallOutcome.OutOfCredit] = "bg-danger",
            [LLMCallOutcome.Failed] = "bg-danger",
            [LLMCallOutcome.Interrupted] = "bg-secondary",
        });
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<LLMsController>("LLMs", nameof(LLMsController.Index), "fa-solid fa-robot", PolicyNames.BoardOrAdmin),
        ]),
    ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry) =>
        configuration.GetOptionalSetting(registry, "Anthropic:ApiKey", "Anthropic", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: AnthropicCredentials.ApiKey);

    void ISectionHealthChecks.AddHealthChecks(IHealthChecksBuilder builder, IConfiguration configuration) =>
        builder.AddCheck<AnthropicHealthCheck>("anthropic-api-reachable", tags: [HealthCheckTags.External]);

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor("llm-calls-prune", typeof(LLMCallsPruneJob), "55 3 * * *",
            "Deletes the model call log older than 90 days.");
    }
}
