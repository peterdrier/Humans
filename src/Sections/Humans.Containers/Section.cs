using System.Globalization;
using Humans.Base.Interfaces;
using Humans.Containers.Authorization;
using Humans.Containers.Contracts;
using Humans.Containers.Data;
using Humans.Containers.Services;
using Humans.Base.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Containers;

public sealed class Section : SectionBase, ISectionDataMigrations
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, ContainersAuditActions>();
        services.AddSectionDbContext<ContainersDbContext>(sentinelTable: "containers");

        services.AddSingleton<IContainerRepository, Repository>();
        services.AddScoped<ContainersCaller>();
        services.AddScoped<Service>();
        services.AddScoped<IContainerService>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<IAuthorizationHandler, ContainerAuthorizationHandler>();
    }

    internal const string EventIdsKey = "containers.event-ids";

    IEnumerable<DataMigration> ISectionDataMigrations.Migrations() =>
    [
        new(EventIdsKey, "Containers",
            "Give every container placement the event of its year",
            "Container placements without an event id, the year fallback that reads them, and the (container, year) key",
            EventIdsStatusAsync, ApplyEventIdsAsync),
    ];

    private static async Task<DataMigrationStatus> EventIdsStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["Container", "Year", "Event"],
            [.. (await sp.GetRequiredService<Service>().GetEventIdPlanAsync(ct))
                .Select(p => (IReadOnlyList<string>)[
                    p.ContainerId.ToString(), p.Year.ToString(CultureInfo.InvariantCulture), p.Event.EventName])]);

    private static Task<int> ApplyEventIdsAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct) =>
        sp.GetRequiredService<Service>().StampEventIdsAsync(ct);
}
