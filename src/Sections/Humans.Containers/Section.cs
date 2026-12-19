using System.Globalization;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Containers.Models;
using Humans.Containers.Authorization;
using Humans.Containers.Contracts;
using Humans.Containers.Controllers;
using Humans.Containers.Data;
using Humans.Containers.Services;
using Humans.Base.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;

[assembly: Humans.Base.Demo.NoDemoStory("The demo runs as a system job, and inventory writes require a signed-in user.")]

namespace Humans.Containers;

public sealed class Section : SectionBase, ISectionAdminNav, ISectionBackfills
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

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ContainerPlacementState.Placed] = "bg-success",
        });
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<InventoryController>("Inventory", nameof(InventoryController.Index), "fa-solid fa-boxes-stacked",
                PolicyNames.CityPlanningMapAdmin),
        ]),
    ];

    internal const string EventIdsKey = "containers.event-ids";

    IEnumerable<Backfill> ISectionBackfills.Backfills() =>
    [
        new(EventIdsKey, "Containers",
            "Give every container placement the event of its year",
            "Container placements without an event id, the year fallback that reads them, and the (container, year) key",
            EventIdsStatusAsync, ApplyEventIdsAsync),
    ];

    private static async Task<BackfillStatus> EventIdsStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["Container", "Year", "Event"],
            [.. (await sp.GetRequiredService<Service>().GetEventIdPlanAsync(ct))
                .Select(p => (IReadOnlyList<string>)[
                    p.ContainerId.ToString(), p.Year.ToString(CultureInfo.InvariantCulture), p.Event.EventName])]);

    private static Task<int> ApplyEventIdsAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct) =>
        sp.GetRequiredService<Service>().StampEventIdsAsync(ct);
}
