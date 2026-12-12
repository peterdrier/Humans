using Humans.Base.Configuration;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Metering;
using Humans.Web.Services;
using Humans.Base.Services.Metering;

namespace Humans.Web.Extensions.Infrastructure;

internal static class TelemetryInfrastructureExtensions
{
    internal static IServiceCollection AddTelemetryInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<GitHubSettings>(configuration.GetSection(GitHubSettings.SectionName));

        // Process-local "who's online" registry — singleton so the dict survives across requests.
        services.AddSingleton<IUserActivityTracker, UserActivityTracker>();

        // Owns the "Humans.Metrics" meter, so every section-declared gauge is exported through the existing
        // AddMeter subscription.
        services.AddSingleton<IMeters, MetersService>();

        // Share process-local page-view and resolution tallies for /Debug/ClientStats and the /Debug/HttpErrors buffer.
        services.AddSingleton<IClientStatsTracker, ClientStatsTracker>();

        // HTTP status-code tally via a MeterListener over the ASP.NET Core hosting meter.
        // Hosted so the listener attaches at startup and counts from the first request.
        services.AddSingleton<HttpStatusTracker>();
        services.AddSingleton<IHttpStatusTracker>(sp => sp.GetRequiredService<HttpStatusTracker>());
        services.AddHostedService(sp => sp.GetRequiredService<HttpStatusTracker>());

        return services;
    }
}
