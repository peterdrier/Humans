using Humans.Camps.Mcp;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models;
using Humans.Base.Models.Tables;
using Humans.Camps.Authorization;
using Humans.Camps.ViewComponents;
using Humans.EarlyEntry.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Google.Contracts;
using Humans.Issues.Contracts;
using Humans.Permissions.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;
using Humans.Audit.Contracts;
using Humans.Camps.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("Camping declarations require a ticketed event and an authenticated attendee. The demo cast has no vendor tickets.")]

namespace Humans.Camps;

/// <summary>
/// The caching decorator is a Singleton owning the canonical per-camp <c>CampInfo</c> projection; the keyed-Scoped
/// inner service owns the repository's unit of work.
/// </summary>
public sealed class Section :
    SectionBase,
    IIssueQueueOwner,
    ISectionRoles,
    ISectionAccessMatrix,
    ISectionAdminNav,
    ISectionAdminTiles,
    ISectionChrome,
    ISectionHandovers,
    ISectionHelp,
    ISectionNav,
    ISectionPermissions,
    ISectionPolicies,
    ISectionSettings,
    ISearchContributor,
    IUserPart
{
    internal const string FreeCampingManage = "FreeCamping.Manage";

    internal static readonly Permission FreeCampingPermission = new(FreeCampingManage,
        "Camps_FreeCampingPermission_Title", "Camps_FreeCampingPermission_Blurb",
        OwnerKinds: [], TopLevelOnly: false, AdminRoles: [], typeof(CampsResource));

    public override string DisplayName => "Barrios";

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.WidgetGallery, typeof(CampsGalleryViewComponent))];

    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(CampsRoles.CampsAdmin, "Camps Admin",
            "Masters of the camp universe. They review registrations, manage settings, and keep the camp ecosystem running smoothly season after season.",
            "fa-solid fa-campground",
            FormerNames: ["CampAdmin"]),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [CampSeasonStatus.Pending] = "bg-warning text-dark",
            [CampSeasonStatus.Active] = "bg-success",
            [CampSeasonStatus.Full] = "bg-warning text-dark",
            [CampSeasonStatus.Rejected] = "bg-danger",
            [CampSeasonStatus.Withdrawn] = "bg-secondary",
            [CampMemberStatus.Pending] = "bg-warning text-dark",
            [CampMemberStatus.Active] = "bg-success",
            [CampMemberStatus.Removed] = "bg-secondary",
            [CampCardState.AcceptingMembers] = "bg-success",
            [CampEeState.OverCap] = "bg-warning text-dark",
            [CampComplianceState.Complete] = "bg-success",
            [CampRegistrationState.Open] = "bg-success",
            [CampRegistrationState.Closed] = "bg-secondary",
            [CampRoleSlotState.OverCapacity] = "bg-warning text-dark",
        });

        services.AddMcpServer().WithTools<CampsTool>();
        services.AddSingleton<IAuditActionContributor, CampsAuditActions>();
        services.AddSingleton<INotificationSourceContributor, CampsNotificationSources>();
        services.AddScoped<INotificationMeterContributor, CampsNotificationMeters>();
        services.AddSectionDbContext<CampsDbContext>(sentinelTable: "camps");

        services.AddSingleton<ICampRepository, CampRepository>();

        services.AddScoped<CampService>();
        services.AddKeyedScoped<ICampManagement>(
            CachingCampService.InnerServiceKey,
            (sp, _) => sp.GetRequiredService<CampService>());
        services.AddKeyedScoped<IUserMerge>(
            CachingCampService.InnerServiceKey,
            (sp, _) => sp.GetRequiredService<CampService>());

        // Owns CampInfo + CampSettingsInfo projection; invalidates after every write through this surface.
        services.AddSingleton<CachingCampService>();
        services.AddSingleton<ICampManagement>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddSingleton<ICampService>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddSingleton<ICampLeadDirectory>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddSingleton<ICampSeeding>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddSingleton<ICampRoleCampAccess>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddSingleton<IEarlyEntryProvider>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddSingleton<IEventSettingsChangeListener>(sp => sp.GetRequiredService<CachingCampService>());

        // Merge, GDPR erasure and role writes change rows the projection serves, so the
        // decorator carries them and drops the projection itself after the inner write.
        services.AddSingleton<IUserMerge>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingCampService>());

        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingCampService>());

        services.AddHostedService(sp => sp.GetRequiredService<CachingCampService>());

        // ICampRoleService resolves to the decorator, which evicts the projection after role writes.
        services.AddScoped<CampRoleService>();
        services.AddKeyedScoped<ICampRoleService>(
            CachingCampService.InnerServiceKey,
            (sp, _) => sp.GetRequiredService<CampRoleService>());
        services.AddSingleton<ICampRoleService>(sp => sp.GetRequiredService<CachingCampService>());
        services.AddScoped<ICampRoleSeeding>(sp => sp.GetRequiredService<CampRoleService>());
        services.AddScoped<IGoogleGroupMembershipSource>(sp => sp.GetRequiredService<CampRoleService>());
        services.AddScoped<ICampRoleAssignment>(sp => sp.GetRequiredService<CampRoleService>());
        // Lazy resolves a circular dep: CampService -> CampRoleService -> ICampRoleCampAccess.
        services.AddTransient(sp => new Lazy<ICampRoleAssignment>(sp.GetRequiredService<ICampRoleAssignment>));
        services.AddScoped<CampCaller>();
        // Lazy: a deletion listener (City Planning) injects ICampService, so resolving them eagerly would be circular.
        services.AddTransient(sp => new Lazy<IEnumerable<ICampDeletionListener>>(sp.GetServices<ICampDeletionListener>));

        services.AddScoped<ICampContactService, CampContactService>();
        services.AddScoped<CampAdminPageBuilder>();
        services.AddScoped<CampCsvExportBuilder>();

        services.AddScoped<IAuthorizationHandler, CampAuthorizationHandler>();

        services.AddScoped<IAuthorizationHandler, CampComplianceAccessHandler>();
    }

    // Issues discovers this seam rather than holding a list of sections.
    string IIssueQueueOwner.QueueKey => "Camps";

    string IIssueQueueOwner.AreaLabelResourceKey => "Issues_Area_Camps";

    IReadOnlyList<string> IIssueQueueOwner.PathSegments => ["camps", "barrios"];

    IReadOnlyList<string> IIssueQueueOwner.OwningRoles => [CampsRoles.CampsAdmin];

    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "Camps",
            SectionName = "Barrios",
            Order = 30,
            Roles = ["Volunteer", "Camp Lead", "CampsAdmin"],
            Features =
            [
                Of("Browse camps", ("Volunteer", Allowed), ("Camp Lead", Allowed), ("CampsAdmin", Allowed)),
                Of("Register a camp", ("Volunteer", Allowed), ("Camp Lead", Allowed), ("CampsAdmin", Allowed)),
                Of("Edit own camp", ("Volunteer", Denied), ("Camp Lead", Allowed), ("CampsAdmin", Allowed)),
                Of("Approve/reject camps", ("Volunteer", Denied), ("Camp Lead", Denied), ("CampsAdmin", Allowed)),
                Of("Camp settings", ("Volunteer", Denied), ("Camp Lead", Denied), ("CampsAdmin", Allowed)),
            ],
        },
    ];

    private static readonly AdminNavItem OverviewLink =
        AdminLink<CampAdminController>("Overview", nameof(CampAdminController.Index), "fa-solid fa-tents", CampsPolicies.Read);

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new("camps.overview", "Barrios", null, Weight: 30) { Tools = [OverviewLink with { Label = "Barrios" }] },
    ];

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            OverviewLink,
            AdminLink<CampAdminController>("Roles", nameof(CampAdminController.Roles), "fa-solid fa-user-tag", CampsPolicies.Read, weight: 10),
            AdminLink<CampComplianceController>("Compliance", nameof(CampComplianceController.Compliance), "fa-solid fa-clipboard-check", CampsPolicies.Compliance, weight: 20),
        ]),
    ];

    IEnumerable<Handover> ISectionHandovers.Handovers() => [RegistrationInfoHandover.Handover];

    IReadOnlyList<SectionHelpEntry> ISectionHelp.HelpEntries => Entries;

    // Read once per process: the markdown ships inside this assembly and never changes at runtime.
    private static readonly IReadOnlyList<SectionHelpEntry> Entries =
    [
        SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "Camps", 50),
    ];

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
        [new("Camp_Plural", Controller: "Camp", Action: "Index", Weight: 10)];

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } = [FreeCampingPermission];

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(CampsPolicies.Read, policy =>
            policy.RequireRole(CampsRoles.CampsAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(CampsPolicies.Manage, policy =>
            policy.RequireRole(CampsRoles.CampsAdmin, RoleNames.Admin));

        options.AddPolicy(FreeCampingManage, policy =>
            policy.AddRequirements(new PermissionRequirement(FreeCampingPermission)));

        // CampsAdmin, Board, Admin OR any team coordinator — the OR lives in
        // CampComplianceAccessHandler so the policy is a single requirement
        // (policy requirements AND together).
        options.AddPolicy(CampsPolicies.Compliance, policy =>
            policy.AddRequirements(new CampComplianceAccessRequirement()));
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("barrios", "Settings_TabBarrios", typeof(CampBarriosSettingsTabViewComponent), CampsPolicies.Manage),
        new SettingsTab("free-camping", "Settings_TabFreeCamping", typeof(FreeCampingSettingsTabViewComponent), FreeCampingManage),
    ];

    IEnumerable<UserPart> IUserPart.Parts() => [new(UserPartSlots.Profile, typeof(MyCampsViewComponent))];

    IEnumerable<SearchCategory> ISearchContributor.Categories() =>
    [
        new("Camp",
            sp => sp.GetRequiredService<IStringLocalizer<CampsResource>>()["Camps_Search_Category"].Value,
            "fa-solid fa-campground", typeof(CampsSearchResultViewComponent), SearchCampsAsync, Weight: 20),
    ];

    private static async Task<IReadOnlyList<SearchHit>> SearchCampsAsync(
        IServiceProvider sp, string query, CancellationToken ct) =>
        [.. (await sp.GetRequiredService<ICampService>().SearchAsync(query, int.MaxValue, ct))
            .Select(c => new SearchHit(c.CampId, c.Name, c.Score))];
}
