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

public sealed class Section : SectionBase, ISectionAdminNav, ISectionHandovers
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

    IEnumerable<Handover> ISectionHandovers.Handovers() => [EventIdsHandover.Handover];
}
