using System.Globalization;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Settings.Contracts;
using Humans.Store.Authorization;
using Humans.Store.Contracts;
using Humans.Store.Data;
using Humans.Store.Services;
using Humans.Store.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Store.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Store;

public sealed class Section :
    SectionBase,
    ISectionRoles,
    ISectionAdminNav,
    ISectionAdminTiles,
    ISectionPermissions,
    ISectionPolicies,
    ISectionSettings,
    ISectionDataMigrations
{
    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(StoreRoles.StoreAdmin, "Store Admin",
            "Quartermasters of the collective shop. They curate the catalog, mind the orders, reconcile the payments, and keep the treasury in sync.",
            "fa-solid fa-store"),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, StoreAuditActions>();

        services.AddSectionDbContext<StoreDbContext>(sentinelTable: "store_orders");

        services.AddSingleton<IStoreRepository, Repository>();
        services.AddScoped<StoreCaller>();
        services.AddScoped<Service>();
        services.AddScoped<CatalogService>();
        services.AddScoped<StoreEvents>();
        services.AddScoped<InvoiceService>();
        services.AddScoped<IStoreAccountingRead>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<StoreTransferBooking>();

        services.AddScoped<IAuthorizationHandler, OrderAuthorizationHandler>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<StoreAdminController>("Catalog", nameof(StoreAdminController.Catalog), "fa-solid fa-tags", StorePolicies.Read),
            AdminLink<StoreAdminController>("Summary", nameof(StoreAdminController.Summary), "fa-solid fa-chart-column", StorePolicies.Read),
            AdminLink<StoreAdminController>("Payments", nameof(StoreAdminController.Payments), "fa-solid fa-credit-card", StorePolicies.Read),
            AdminLink<StoreAdminController>("Team transfers", nameof(StoreAdminController.Transfers), "fa-solid fa-right-left", StorePolicies.Read),
            AdminLink<StoreAdminController>("Order years", nameof(StoreAdminController.OrderYears), "fa-solid fa-calendar-check", StorePolicies.Read),
            AdminLink<StoreAdminController>("Payment methods", nameof(StoreAdminController.PaymentMethods), "fa-solid fa-wrench", StorePolicies.Read)
        ])
    ];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new AdminTile("store.orders", "Store orders", OrdersAsync,
            Policy: StorePolicies.Read, Weight: 120)
    ];

    private static async ValueTask<AdminTileValue?> OrdersAsync(IServiceProvider sp, CancellationToken ct)
    {
        var activeEvent = sp.GetRequiredService<ISettingsService>().GetActiveEventSettings();
        if (activeEvent is null)
            return new AdminTileValue("", Detail: "no active event", Secondary: "—");

        var summary = await sp.GetRequiredService<Service>().GetStoreSummaryAsync(activeEvent.Id, ct);
        var orders = summary.ByCounterparty.Count;
        var totalEur = summary.ByCounterparty.Sum(o => o.TotalDueEur);
        return new AdminTileValue(orders.ToString("N0", CultureInfo.CurrentCulture), Detail: string.Create(CultureInfo.CurrentCulture, $"€{totalEur:N0} total, active event"));
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(StorePolicies.Read, policy =>
            policy.RequireRole(StoreRoles.StoreAdmin, FinanceRoles.FinanceAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(StorePolicies.Manage, policy =>
            policy.RequireRole(StoreRoles.StoreAdmin, FinanceRoles.FinanceAdmin, RoleNames.Admin));
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("store", "Settings_TabStore", typeof(StoreSettingsTabViewComponent), StorePolicies.Manage)
    ];

    internal const string EventIdsKey = "store.event-ids";

    IEnumerable<DataMigration> ISectionDataMigrations.Migrations() =>
    [
        new(EventIdsKey, "Store",
            "Give every store product and order the event of its year",
            "Store products and orders without an event id, and the year fallback that reads them",
            EventIdsStatusAsync, ApplyEventIdsAsync),
    ];

    private static async Task<DataMigrationStatus> EventIdsStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["Year", "Products", "Orders", "Event"],
            [.. (await sp.GetRequiredService<Service>().GetEventIdPlanAsync(ct))
                .Select(p => (IReadOnlyList<string>)[
                    p.Year.ToString(CultureInfo.InvariantCulture),
                    p.Products.ToString(CultureInfo.InvariantCulture),
                    p.Orders.ToString(CultureInfo.InvariantCulture),
                    p.Event.EventName])]);

    private static Task<int> ApplyEventIdsAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct) =>
        sp.GetRequiredService<Service>().StampEventIdsAsync(ct);

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } =
    [
        new(StorePermissions.TeamOrders, "Store_Permission_TeamOrders_Title", "Store_Permission_TeamOrders_Blurb",
            [TeamOwner.Kind], TopLevelOnly: true, AdminRoles: [StoreRoles.StoreAdmin, TeamsRoles.TeamsAdmin],
            typeof(StoreResource)),
    ];
}
