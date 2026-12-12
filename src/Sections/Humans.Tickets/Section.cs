using System.Globalization;
using Humans.Base.Authorization;
using Humans.Settings.Contracts;
using Humans.Base.Configuration;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models;
using Humans.Base.Models.Tables;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Issues.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain.Checkout;
using Humans.Tickets.Health;
using Humans.Tickets.Jobs;
using Humans.Tickets.Models;
using Humans.Tickets.Services;
using Humans.Tickets.Services.Checkout;
using Humans.Tickets.Services.Delivery;
using Humans.Tickets.Services.Stores;
using Humans.Tickets.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;
using Humans.Tickets.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("Vendor mirror: ticket data arrives through the ticket vendor sync.")]

namespace Humans.Tickets;

public sealed class Section :
    SectionBase,
    IIssueQueueOwner,
    ISectionRoles,
    ISectionAccessMatrix,
    ISectionAdminNav,
    ISectionAdminTiles,
    ISectionChrome,
    ISectionConfiguration,
    ISectionHealthChecks,
    ISectionHelp,
    ISectionJobs,
    ISectionMemberDashboard,
    ISectionPolicies,
    ISectionSettings,
    ISectionDataMigrations,
    IUserPart
{
    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.WidgetGallery, typeof(TicketsGalleryViewComponent))];

    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(TicketsRoles.TicketsAdmin, "Tickets Admin",
            "They conjure tickets from vendor APIs, match purchases to humans, and make sure the numbers add up before the gates open.",
            "fa-solid fa-ticket",
            FormerNames: ["TicketAdmin"]),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        // The port owns its settings, so replacing the vendor adapter does not take them along.
        var ticketVendorApiKey = Environment.GetEnvironmentVariable("TICKET_VENDOR_API_KEY") ?? string.Empty;
        services.Configure<TicketVendorSettings>(opts =>
        {
            configuration.GetSection(TicketVendorSettings.SectionName).Bind(opts);
            opts.ApiKey = ticketVendorApiKey;
        });

        services.AddSingleton<IAuditActionContributor, TicketsAuditActions>();
        services.AddSectionDbContext<TicketsDbContext>(sentinelTable: "ticket_orders");

        services.AddSingleton<ITicketRepository, TicketRepository>();
        // Gate-terminal account management, provisioned from /Tickets/Admin/Gate.
        services.AddScoped<GateTerminalAccountSeeder>();
        // Every service that writes cached ticket rows is a keyed inner behind the one Singleton decorator, which
        // evicts on its own write pass-through; the unkeyed interfaces resolve to the decorator.
        // interfaces (and the GDPR / merge fan-outs) resolve to the decorator.
        services.AddKeyedScoped<ITicketManagement, TicketQueryService>(CachingTicketQueryService.InnerServiceKey);
        services.AddKeyedScoped<ITicketSyncService, TicketSyncService>(CachingTicketQueryService.InnerServiceKey);
        services.AddKeyedScoped<IAttendeeContactImportService, AttendeeContactImportService>(
            CachingTicketQueryService.InnerServiceKey);

        services.AddSingleton<CachingTicketQueryService>();
        services.AddSingleton<ITicketManagement>(sp => sp.GetRequiredService<CachingTicketQueryService>());
        services.AddSingleton<ITicketService>(sp => sp.GetRequiredService<CachingTicketQueryService>());
        services.AddSingleton<ITicketSyncService>(sp => sp.GetRequiredService<CachingTicketQueryService>());
        services.AddSingleton<IAttendeeContactImportService>(sp => sp.GetRequiredService<CachingTicketQueryService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingTicketQueryService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CachingTicketQueryService>());
        services.AddHostedService(sp => sp.GetRequiredService<CachingTicketQueryService>());
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingTicketQueryService>().OrdersCacheStats);
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingTicketQueryService>().UserHoldingsCacheStats);

        // Bound by whichever vendor adapter section is registered; Tickets never names it.
        services.AddSingleton<CachingTicketVendorService>();
        services.AddSingleton<ITicketVendorService>(sp => sp.GetRequiredService<CachingTicketVendorService>());
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingTicketVendorService>().EventSummaryCacheStats);

        services.AddScoped<TicketsEmails>();
        services.AddScoped<IEmailPreviewContributor, TicketsEmailPreviews>();
        services.AddScoped<ICommunicationPreferenceLock, TicketingPreferenceLock>();
        services.AddScoped<IUserEmailLock, TicketEmailLock>();

        services.AddSingleton<ITicketTransferRepository, TicketTransferRepository>();

        services.AddScoped<TicketVendorGateway>();
        services.AddScoped<ITicketDiscountCodes>(sp => sp.GetRequiredService<TicketVendorGateway>());

        services.AddScoped<TicketDashboardPageBuilder>();

        services.AddScoped<IOnsiteRosterService, OnsiteRosterService>();

        services.AddSingleton<IEventParticipationRepository, EventParticipationRepository>();
        services.AddScoped<EventParticipationService>();
        services.AddScoped<IEventParticipationManagement>(sp => sp.GetRequiredService<EventParticipationService>());
        services.AddScoped<ITicketWrite>(sp => sp.GetRequiredService<EventParticipationService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<EventParticipationService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<EventParticipationService>());
        services.AddScoped<IUserParticipationBackfillService, UserParticipationBackfillService>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [TicketAttendeeStatus.Valid] = "bg-success",
            [TicketAttendeeStatus.CheckedIn] = "bg-info",
            [TicketAttendeeStatus.Void] = "bg-danger",
            [TicketPaymentStatus.Paid] = "bg-success",
            [TicketPaymentStatus.Pending] = "bg-warning text-dark",
            [TicketPaymentStatus.Refunded] = "bg-danger",
            [TicketPaymentStatus.Cancelled] = "bg-secondary",
            [TicketSalesMode.Open] = "bg-success",
            [TicketSalesMode.ResaleOnly] = "bg-info",
            [TicketSalesMode.Closed] = "bg-secondary",
            [TicketSalesMode.InvitedOnly] = "bg-warning text-dark",
            [TicketCheckoutOrderState.Created] = "bg-secondary",
            [TicketCheckoutOrderState.Pending] = "bg-warning text-dark",
            [TicketCheckoutOrderState.Processing] = "bg-warning text-dark",
            [TicketCheckoutOrderState.Paid] = "bg-success",
            [TicketCheckoutOrderState.Failed] = "bg-danger",
            [TicketCheckoutOrderState.Expired] = "bg-secondary",
            [TicketCheckoutOrderState.Cancelled] = "bg-secondary",
            [TicketCheckoutTicketState.Valid] = "bg-success",
            [TicketCheckoutTicketState.Offered] = "bg-info",
            [TicketCheckoutTicketState.Resold] = "bg-secondary",
            [TicketCheckoutTicketState.Void] = "bg-danger",
            [TicketResaleOfferState.Open] = "bg-info",
            [TicketResaleOfferState.Reserved] = "bg-warning text-dark",
            [TicketResaleOfferState.Sold] = "bg-success",
            [TicketResaleOfferState.Withdrawn] = "bg-secondary",
            [RefundState.Succeeded] = "bg-success",
            [RefundState.Pending] = "bg-warning text-dark",
            [RefundState.Failed] = "bg-danger",
            [RefundState.ManualRequired] = "bg-danger",
        });

        services.AddScoped<TicketSyncJob>();

        // The checkout lane: each ticketing platform is its own adapter section registering an ITicketingPlatform.
        services.AddSingleton<ITicketCheckoutRepository, TicketCheckoutRepository>();
        services.AddSingleton<ITicketRulesSource, GitHubTicketRulesSource>();
        services.AddScoped<TicketHolderParticipation>();
        services.AddScoped<TicketsCaller>();
        services.AddScoped<TicketCheckoutService>();
        services.AddScoped<ITicketCheckoutService>(sp => sp.GetRequiredService<TicketCheckoutService>());
        services.AddScoped<ITicketingPlatformEvents>(sp => sp.GetRequiredService<TicketCheckoutService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<TicketCheckoutService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<TicketCheckoutService>());
        services.AddScoped<ITicketGateLookup, TicketGateLookup>();
        services.AddScoped<ITicketReconService, TicketReconService>();
        services.AddSingleton<TicketCodeImages>();
        services.AddScoped<TicketDeliveryService>();
        services.AddScoped<TicketJoinInvitationJob>();
        services.AddScoped<ITicketDelivery, TicketDeliveryHandOff>();
        services.AddScoped<TicketCheckoutReconcileJob>();
        services.AddScoped<TicketReconJob>();
        services.AddScoped<TicketResaleRefundJob>();
        services.AddScoped<TicketEventErasureJob>();
    }

    string IIssueQueueOwner.QueueKey => "Tickets";

    string IIssueQueueOwner.AreaLabelResourceKey => "Issues_Area_Tickets";

    IReadOnlyList<string> IIssueQueueOwner.PathSegments => ["tickets"];

    IReadOnlyList<string> IIssueQueueOwner.OwningRoles => [TicketsRoles.TicketsAdmin];

    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "Tickets",
            SectionName = "Tickets",
            Order = 70,
            Roles = ["Board", "TicketsAdmin"],
            Features =
            [
                Of("View tickets & orders", ("Board", Allowed), ("TicketsAdmin", Allowed)),
                Of("Sync operations", ("Board", Denied), ("TicketsAdmin", Allowed)),
                Of("Discount codes", ("Board", Allowed), ("TicketsAdmin", Allowed)),
            ]
        }
    ];

    private static readonly AdminNavItem SalesLink =
        AdminLink<TicketsSalesAdminController>("Sales", nameof(TicketsSalesAdminController.Index), "fa-solid fa-cash-register", TicketsPolicies.Read, weight: 40);

    private static readonly AdminNavItem FindOrderLink =
        AdminLink<TicketsSupportAdminController>("Find an order", nameof(TicketsSupportAdminController.Lookup), "fa-solid fa-magnifying-glass", TicketsPolicies.Read, weight: 50);

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<TicketController>("Tickets", nameof(TicketController.Index), "fa-solid fa-ticket", TicketsPolicies.Read, weight: 0),
            AdminLink<TicketsContactsAdminController>("Attendee contacts", nameof(TicketsContactsAdminController.Index), "fa-solid fa-address-book", TicketsPolicies.Read, weight: 20),
            AdminLink<TicketsOnsiteAdminController>("Onsite roster", nameof(TicketsOnsiteAdminController.Index), "fa-solid fa-clipboard-list", PolicyNames.ScannerAccess, weight: 30),
            SalesLink,
            // Also places the support pages (report, refunds, resale queue, ticket) in the admin shell; they name Sales as their parent.
            FindOrderLink
        ])
    ];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new AdminTile("tickets.holders", "Tickets", TicketHoldersAsync, TicketsPolicies.Read, Weight: 20)
        {
            Tools = [FindOrderLink, SalesLink]
        }
    ];

    private static async ValueTask<AdminTileValue?> TicketHoldersAsync(IServiceProvider sp, CancellationToken ct)
    {
        var activeEvent = sp.GetRequiredService<ISettingsService>().GetActiveEventSettings();
        if (activeEvent is null)
            return new AdminTileValue("—", Detail: "no active event");

        var living = (await sp.GetRequiredService<IUserService>().GetAllUserInfosAsync(ct))
            .Select(u => u.Id).ToHashSet();
        var count = (await sp.GetRequiredService<ITicketService>().GetAllParticipationsAsync(ct))
            .Count(p => p.EventSettingsId == activeEvent.Id && p.HasTicket && living.Contains(p.UserId));
        return new AdminTileValue(count.ToString("N0", CultureInfo.CurrentCulture), Detail: "ticket holders");
    }

    internal const string EventIdsKey = "tickets.event-ids";

    IEnumerable<DataMigration> ISectionDataMigrations.Migrations() =>
    [
        new(EventIdsKey, "Tickets",
            "Give every participation record the event of its year",
            "Participation records without an event id and the year fallback that reads them",
            EventIdsStatusAsync, ApplyEventIdsAsync),
    ];

    private static async Task<DataMigrationStatus> EventIdsStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["Year", "Event"],
            [.. (await sp.GetRequiredService<EventParticipationService>().GetEventIdPlanAsync(ct))
                .Select(p => (IReadOnlyList<string>)[p.Year.ToString(CultureInfo.InvariantCulture), p.Event.EventName])]);

    private static Task<int> ApplyEventIdsAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct) =>
        sp.GetRequiredService<EventParticipationService>().StampEventIdsAsync(ct);

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "TicketVendor:EventId", "Ticket Vendor");
        configuration.GetOptionalSetting(registry, "TicketVendor:Provider", "Ticket Vendor");
        configuration.GetOptionalSetting(registry, "TicketVendor:SyncIntervalMinutes", "Ticket Vendor");

        registry.RegisterEnvironmentVariable("TICKET_VENDOR_API_KEY", "Ticket Vendor", isSensitive: true,
            importance: ConfigurationImportance.Recommended);
    }

    void ISectionHealthChecks.AddHealthChecks(IHealthChecksBuilder builder, IConfiguration configuration)
    {
        builder.AddCheck<TicketVendorHealthCheck>("ticket-vendor", tags: [HealthCheckTags.External]);
    }

    IReadOnlyList<SectionHelpEntry> ISectionHelp.HelpEntries => Entries;

    private static readonly IReadOnlyList<SectionHelpEntry> Entries =
    [
        SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "Tickets", 90),
    ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var registry = services.GetRequiredService<ConfigurationRegistry>();
        var syncIntervalMinutes = configuration.GetSettingValue(
            registry, "TicketVendor:SyncIntervalMinutes", "Ticket Vendor", defaultValue: 15);

        yield return new RecurringJobDescriptor(
            "tickets-vendor-sync", typeof(TicketSyncJob), $"*/{syncIntervalMinutes} * * * *",
            "Pulls ticket orders from the ticket vendor. Skipped while the scheduled sync is off on `/Settings#tickets`.");

        // Catches webhooks that never arrived; the webhook is only a nudge.
        yield return new RecurringJobDescriptor(
            "tickets-checkout-reconcile", typeof(TicketCheckoutReconcileJob), "*/5 * * * *",
            "Settles open checkout orders whose payment confirmation never arrived.");

        // The daily financial check of every platform against Humans' orders; reads only.
        yield return new RecurringJobDescriptor("tickets-checkout-recon", typeof(TicketReconJob), "45 4 * * *",
            "Checks every ticketing platform's money against Humans' orders, read only, and mails the ticketing team what doesn't match.");

        // Evening in Spain (cron is UTC): pays the resale refunds whose buyer's order has held.
        yield return new RecurringJobDescriptor("tickets-resale-refund-batch", typeof(TicketResaleRefundJob), "0 19 * * *",
            "Refunds holders whose ticket sold in resale, once the buyer's payment has held. One audit entry per event.");

        // After users-account-deletions (00:00 UTC), so held deletions erase their orders before the event's data goes.
        // Started by checkout, not on a clock: one mail run at a time, after the payment or resale step that needs it.
        yield return new RecurringJobDescriptor(TicketDeliveryHandOff.JobId, typeof(TicketDeliveryService), "",
            "Emails what a checkout step needs: the tickets and receipt once paid, a payment that ended, a resale sold or unsold, a renamed ticket.");

        // Late morning in Spain, two to three days after the tickets were emailed.
        yield return new RecurringJobDescriptor("tickets-join-invitations", typeof(TicketJoinInvitationJob), "0 10 * * *",
            "Invites each ticket holder to volunteer, two days after their tickets were emailed, if the ticket is still valid.");

        yield return new RecurringJobDescriptor("tickets-event-erasure", typeof(TicketEventErasureJob), "10 5 * * *",
            "Erases each event's personal data at its ticketing platform once the post-event hold has passed.");
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("tickets", "Settings_TabTickets", typeof(TicketsSettingsTabViewComponent), TicketsPolicies.Manage)
    ];

    IEnumerable<ChromeComponent> ISectionMemberDashboard.Components() =>
    [
        new ChromeComponent(ChromeSlots.MemberDashboard, typeof(MemberTicketStatusViewComponent), Weight: 20),
        new ChromeComponent(ChromeSlots.GuestPage, typeof(GuestTicketOrdersViewComponent))
    ];

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(TicketsPolicies.Read, policy =>
            policy.RequireRole(TicketsRoles.TicketsAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(TicketsPolicies.Manage, policy =>
            policy.RequireRole(TicketsRoles.TicketsAdmin, RoleNames.Admin));

        // Tickets owns these because every consumer (Gate, Scanner, the onsite roster) already depends on Tickets.
        options.AddPolicy(PolicyNames.ScannerAccess, policy =>
            policy.AddRequirements(new TicketsAdminOrGateTerminalRequirement(admitsBoard: true)));

        // Gate write actions (/Gate/Decision, /Gate/Undo): the ScannerAccess principals minus Board, which
        // reads the gate and admits no one.
        options.AddPolicy(PolicyNames.GateAdmit, policy =>
            policy.AddRequirements(new TicketsAdminOrGateTerminalRequirement(admitsBoard: false)));
    }

    /// <summary>
    /// Ticket-admin roles OR the shared gate-terminal account (by well-known id — it holds no roles), in one
    /// assertion because a policy's requirements AND together.
    /// </summary>
    private sealed class TicketsAdminOrGateTerminalRequirement(bool admitsBoard) : AssertionRequirement(ctx =>
        ctx.User.IsInRole(TicketsRoles.TicketsAdmin)
        || (admitsBoard && ctx.User.IsInRole(RoleNames.Board))
        || ctx.User.IsInRole(RoleNames.Admin)
        || ctx.User.HasClaim(System.Security.Claims.ClaimTypes.NameIdentifier, SystemUserIds.GateTerminal.ToString())),
        IDescribedRequirement
    {
        public IReadOnlyList<string> Admits => admitsBoard
            ? [TicketsRoles.TicketsAdmin, RoleNames.Board, RoleNames.Admin]
            : [TicketsRoles.TicketsAdmin, RoleNames.Admin];
    }

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.Profile, typeof(OnsiteChipViewComponent), Weight: 10),
        new(UserPartSlots.ProfileSidebar, typeof(TicketHoldingsViewComponent)),
        new(UserPartSlots.AdminDetailSidebar, typeof(TicketHoldingsViewComponent)),
        new(UserPartSlots.ProfileSidebar, typeof(IssuedTicketsViewComponent)),
        new(UserPartSlots.AdminDetailSidebar, typeof(IssuedTicketsViewComponent)),
    ];
}
