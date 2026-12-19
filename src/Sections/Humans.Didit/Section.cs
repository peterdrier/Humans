using Humans.Base.Configuration;
using Humans.Base.Demo;
using Humans.Base.Interfaces;
using Humans.Didit.Contracts;
using Humans.Didit.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

[assembly: NoDemoStory("Vendor connector: stores nothing; demo hosts get the fake client.")]

namespace Humans.Didit;

/// <summary>
/// The real client runs whenever <c>Didit:ApiKey</c> and <c>Didit:WorkflowId</c> are both set. Without them a
/// non-production host gets the in-memory fake; Production keeps the real client, which refuses each call naming the
/// missing key.
/// </summary>
public sealed class Section : SectionBase, ISectionConfiguration
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(DiditOptions.SectionName);
        services.Configure<DiditOptions>(settings);

        var configured = settings.Get<DiditOptions>()?.IsConfigured == true;
        if (!configured && DemoRegistration.IsDemoEnvironment(configuration))
        {
            services.AddSingleton<FakeDiditService>();
            services.AddSingleton<IDiditService>(sp => sp.GetRequiredService<FakeDiditService>());
        }
        else
        {
            services.AddHttpClient<IDiditService, DiditClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        }
    }

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "Didit:ApiKey", "Didit", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: DiditCredentials.ApiKey);
        configuration.GetOptionalSetting(registry, "Didit:WorkflowId", "Didit",
            importance: ConfigurationImportance.Recommended, setup: DiditCredentials.ApiKey);
    }
}
