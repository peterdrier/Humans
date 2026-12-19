using Humans.Base.Configuration;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models.Tables;
using Humans.Rideshare.Models;
using Humans.Gdpr.Contracts;
using Humans.Rideshare.Contracts;
using Humans.Rideshare.Data;
using Humans.Rideshare.Domain;
using Humans.Rideshare.Services;
using Humans.Rideshare.Services.Routing;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Rideshare.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Rideshare;

public sealed class Section :
    SectionBase,
    ISectionRoles,
    ISectionAdminNav,
    ISectionPolicies,
    ISectionConfiguration
{
    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(RideshareRoles.RideshareAdmin, "Rideshare Admin",
            "Road captains. They set the event's destination and travel windows, watch the season statistics, and keep the day roster of trips and riders.",
            "fa-solid fa-car"),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, RideshareAuditActions>();
        services.AddSingleton<INotificationSourceContributor, RideshareNotificationSources>();
        services.AddSectionDbContext<RideshareDbContext>(sentinelTable: "rideshare_trips");

        services.AddSingleton<IRideshareRepository, RideshareRepository>();

        services.Configure<RouteProviderOptions>(o =>
        {
            o.ApiKey = Environment.GetEnvironmentVariable("ORS_API_KEY") ?? "";
            o.BaseUrl = configuration["Rideshare:RouteProvider:BaseUrl"] ?? "https://api.openrouteservice.org";
        });
        services.AddHttpClient<IRouteProvider, OpenRouteServiceClient>(client =>
                client.Timeout = TimeSpan.FromSeconds(30))
            // The geocode request carries the API key in its query string; the default
            // HttpClient logger prints request URLs at Information, which would leak it.
            .RemoveAllLoggers();

        services.AddKeyedScoped<IRideshareService, RideshareService>(CachingRideshareService.InnerServiceKey);
        services.AddScoped<INotificationMeterContributor>(sp =>
            (RideshareService)sp.GetRequiredKeyedService<IRideshareService>(CachingRideshareService.InnerServiceKey));
        services.AddSingleton<CachingRideshareService>();
        services.AddSingleton<IRideshareService>(sp => sp.GetRequiredService<CachingRideshareService>());

        // GDPR and account-merge fan-outs bind to the decorator, not the inner: erasure and
        // the merge fold change cached rows.
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingRideshareService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CachingRideshareService>());

        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingRideshareService>().SnapshotCacheStats);
        services.AddSingleton<IEventSettingsChangeListener>(sp => sp.GetRequiredService<CachingRideshareService>());

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [TripStatus.Active] = "bg-success",
            [TripStatus.Cancelled] = "bg-dark",
            [RequestStatus.Active] = "bg-success",
            [RequestStatus.Cancelled] = "bg-dark",
            [InterestStatus.Pending] = "bg-warning text-dark",
            [InterestStatus.Accepted] = "bg-success",
            [InterestStatus.Declined] = "bg-secondary",
            [InterestStatus.Withdrawn] = "bg-dark",
            [RideRequestMatch.Matched] = "bg-success",
        });
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<RideshareAdminController>("Settings & stats", nameof(RideshareAdminController.Index), "fa-solid fa-car", RidesharePolicies.Read),
            AdminLink<RideshareAdminController>("Day roster", nameof(RideshareAdminController.Day), "fa-solid fa-calendar-day", RidesharePolicies.Read),
        ]),
    ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "Rideshare:RouteProvider:BaseUrl", "Rideshare");
        registry.RegisterEnvironmentVariable("ORS_API_KEY", "Rideshare", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: RideshareCredentials.OpenRouteServiceKey);
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(RidesharePolicies.Read, policy =>
            policy.RequireRole(RideshareRoles.RideshareAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(RidesharePolicies.Manage, policy =>
            policy.RequireRole(RideshareRoles.RideshareAdmin, RoleNames.Admin));
    }
}
