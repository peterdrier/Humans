using Humans.Google.Contracts;
using System.Globalization;
using Humans.Base;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models;
using Humans.Base.Models.Tables;
using Humans.Calendar.Contracts;
using Humans.EarlyEntry.Contracts;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Issues.Contracts;
using Humans.Onboarding.Contracts;
using Humans.Settings.Contracts;
using Humans.Shifts.Authorization;
using Humans.Shifts.Contracts;
using Humans.Shifts.Data;
using Humans.Shifts.Helpers;
using Humans.Shifts.Mcp;
using Humans.Shifts.Models;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Demo;
using Humans.Base.Demo;
using Humans.Shifts.ViewComponents;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Humans.Permissions.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NodaTime;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;
using Humans.Shifts.Controllers;

namespace Humans.Shifts;

public sealed class Section :
    SectionBase,
    IIssueQueueOwner,
    ISectionRoles,
    ISectionAccessMatrix,
    ISectionAdminNav,
    ISectionAdminTiles,
    ISectionChrome,
    ISectionHelp,
    ISectionJobs,
    ISectionMemberDashboard,
    ISectionNav,
    IOnboardingShiftsStep,
    ISectionPermissions,
    ISectionPolicies,
    ISectionSettings,
    ISectionThingsToDo,
    ITeamShiftsParts,
    ISearchContributor,
    IUserPart
{
    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(ShiftsRoles.ShiftsAdmin, "Shifts Admin",
            "The welcoming committee and the rota keepers. They shepherd new humans through onboarding, run shift management system-wide, and make sure no one gets lost along the way.",
            "fa-solid fa-hand-holding-heart"),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, ShiftsAuditActions>();
        services.AddSingleton<INotificationSourceContributor, ShiftsNotificationSources>();
        services.AddSectionDbContext<ShiftsDbContext>(sentinelTable: "shifts");

        services.AddScoped<ShiftRepository>();
        services.AddScoped<IShiftManagementRepository>(sp => sp.GetRequiredService<ShiftRepository>());
        // Inner services are keyed-only: every write goes through CachingShiftService, which refreshes the rotas it touched.
        const string inner = CachingShiftService.InnerServiceKey;
        services.AddScoped<ShiftsCaller>();
        services.AddKeyedScoped<ShiftManagementService>(inner);
        services.AddScoped<INotificationMeterContributor>(sp => sp.GetRequiredKeyedService<ShiftManagementService>(inner));
        services.AddKeyedScoped<IShiftManagement>(inner, (sp, k) => sp.GetRequiredKeyedService<ShiftManagementService>(k));
        services.AddKeyedScoped<IShiftRotaRows>(inner, (sp, k) => sp.GetRequiredKeyedService<ShiftManagementService>(k));
        services.AddKeyedScoped<IUserMerge>(inner, (sp, k) => sp.GetRequiredKeyedService<ShiftManagementService>(k));

        services.AddKeyedScoped<ShiftSignupService>(inner);
        services.AddKeyedScoped<IShiftSignupService>(inner, (sp, k) => sp.GetRequiredKeyedService<ShiftSignupService>(k));
        services.AddKeyedScoped<IUserMerge>(inner, (sp, k) => sp.GetRequiredKeyedService<ShiftSignupService>(k));
        services.AddKeyedScoped<IShiftRowView, ShiftViewService>(inner);
        // Read-only, so it needs no cache refresh.
        services.AddScoped<ICalendarFeedContributor>(sp => sp.GetRequiredKeyedService<ShiftSignupService>(inner));
        // Sends notices only, so it needs no cache refresh either.
        services.AddScoped(sp => new ShiftWeeklyDigestJob(sp.GetRequiredKeyedService<ShiftSignupService>(inner)));

        services.AddSingleton<CachingShiftService>();
        services.AddSingleton<IShiftRotaRows>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftManagement>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftService>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftVolunteerProfiles>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftSeeding>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftSignupService>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftSignups>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftSignupSeeding>(sp => sp.GetRequiredService<CachingShiftService>());

        services.AddDemoStory<ShiftsDemoStory>(configuration);
        services.AddSingleton<IShiftRowView>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IShiftView>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<IUserMerge>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingShiftService>());
        services.AddHostedService(sp => sp.GetRequiredService<CachingShiftService>());

        services.AddScoped<IBurnSettingsService>(sp => sp.GetRequiredService<EventCalendarResolver>());

        services.AddScoped<EventCalendarResolver>();

        services.AddScoped<IVolunteerTrackingRepository, VolunteerTrackingRepository>();
        services.AddScoped<VolunteerTrackingService>();
        services.AddScoped<IVolunteerTrackingManagement>(sp => sp.GetRequiredService<VolunteerTrackingService>());
        services.AddScoped<IVolunteerTrackingService>(sp => sp.GetRequiredService<VolunteerTrackingService>());
        services.AddKeyedScoped<IUserMerge>(inner, (sp, _) => sp.GetRequiredService<VolunteerTrackingService>());
        services.AddScoped<VolunteerTrackingExportService>();
        services.AddScoped<IVolunteerTrackingExportService>(sp =>
            sp.GetRequiredService<VolunteerTrackingExportService>());
        services.AddScoped<IEarlyEntryProvider>(sp =>
            sp.GetRequiredService<VolunteerTrackingExportService>());
        services.AddScoped<VolunteerTrackingXlsxBuilder>();

        services.AddScoped<ShiftBrowsePageBuilder>();
        services.AddScoped<ShiftAdminPageBuilder>();
        services.AddScoped<ShiftDashboardPageBuilder>();
        services.AddScoped<ShiftVolunteerSearchBuilder>();

        services.AddScoped<IWorkloadService, WorkloadService>();
        services.AddScoped<IGoogleGroupMembershipSource, ShiftGoogleGroupSource>();

        services.AddScoped<IRotaCoordinatorMessageService, RotaCoordinatorMessageService>();

        services.AddScoped<ShiftsEmails>();
        services.AddScoped<IEmailPreviewContributor, ShiftsEmailPreviews>();

        services.AddScoped<IAuthorizationHandler, IsAnyTeamManagerOrCoordinatorHandler>();
        services.AddScoped<IAuthorizationHandler, ShiftsManagerHandler>();
        services.AddMcpServer().WithTools<ShiftsTool>().WithTools<ShiftManagerTool>();

        // Base cannot name these enums, so the section registers them. An unregistered value falls back to
        // "bg-secondary" silently.
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ShiftPeriod.Build] = "bg-info",
            [ShiftPeriod.Event] = "bg-success",
            [ShiftPeriod.Strike] = "bg-secondary",

            [SignupStatus.Pending] = "bg-warning text-dark",
            [SignupStatus.Confirmed] = "bg-success",
            [SignupStatus.Refused] = "bg-danger",
            [SignupStatus.Bailed] = "bg-secondary",
            [SignupStatus.Cancelled] = "bg-dark",
            [SignupStatus.NoShow] = "bg-danger",

            [RotaPeriod.Build] = "bg-info",
            [RotaPeriod.Event] = "bg-success",
            [RotaPeriod.Strike] = "bg-secondary",
            [RotaPeriod.All] = "bg-primary",

            [ShiftPriority.Normal] = "bg-secondary",
            [ShiftPriority.Important] = "bg-warning text-dark",
            [ShiftPriority.Essential] = "bg-danger",

            [MyShiftState.SignedUp] = "bg-success",
            [MyShiftState.SignedUpPartly] = "bg-success",
            [MyShiftState.NeedsHelp] = "bg-warning text-dark",

            [RotaVisibility.Hidden] = "bg-warning text-dark",

            [VolunteerAvailability.Available] = "bg-warning text-dark",
        });
    }

    string IIssueQueueOwner.QueueKey => "Shifts";

    string IIssueQueueOwner.AreaLabelResourceKey => "Issues_Area_Shifts";

    IReadOnlyList<string> IIssueQueueOwner.PathSegments => ["shifts", "vol"];

    IReadOnlyList<string> IIssueQueueOwner.OwningRoles => [ShiftsRoles.ShiftsAdmin];

    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "Shifts",
            SectionName = "Shifts",
            Order = 10,
            Roles = ["Volunteer", "Coordinator", "ShiftsAdmin"],
            Features =
            [
                Of("Browse shifts", ("Volunteer", Allowed), ("Coordinator", Allowed), ("ShiftsAdmin", Allowed)),
                Of("Sign up for shifts", ("Volunteer", Allowed), ("Coordinator", Allowed), ("ShiftsAdmin", Allowed)),
                Of("My Shifts & availability", ("Volunteer", Allowed), ("Coordinator", Allowed), ("ShiftsAdmin", Allowed)),
                Of("Create/edit rotas & shifts", ("Volunteer", Denied), ("Coordinator", Allowed), ("ShiftsAdmin", Allowed)),
                Of("Approve/refuse signups", ("Volunteer", Denied), ("Coordinator", Allowed), ("ShiftsAdmin", Allowed)),
                Of("Voluntell", ("Volunteer", Denied), ("Coordinator", Allowed), ("ShiftsAdmin", Allowed)),
                Of("Staffing dashboard", ("Volunteer", Denied), ("Coordinator", Allowed), ("ShiftsAdmin", Allowed)),
            ],
        },
    ];

    private static readonly AdminNavItem DashboardLink =
        AdminLink<ShiftDashboardController>("Dashboard", nameof(ShiftDashboardController.Index), "fa-solid fa-gauge", ShiftsPolicies.DepartmentRead);

    private static readonly AdminNavItem WorkloadLink =
        AdminLink<ShiftWorkloadAdminController>("Workload", nameof(ShiftWorkloadAdminController.Index), "fa-solid fa-scale-unbalanced", ShiftsPolicies.Read);

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            DashboardLink,
            AdminLink<ShiftsController>("Summary by camp", nameof(ShiftsController.Summary), "fa-solid fa-campground", ShiftsPolicies.DepartmentRead),
            AdminLink<VolunteerTrackingController>("Volunteer tracking", nameof(VolunteerTrackingController.Index), "fa-solid fa-user-clock", ShiftsPolicies.Read),
            WorkloadLink,
            AdminLink<ShiftDashboardController>("Post-event stats", nameof(ShiftDashboardController.PostEventStats), "fa-solid fa-chart-bar", ShiftsPolicies.Read),
            AdminLink<ShiftCopyAdminController>("Copy last event", nameof(ShiftCopyAdminController.Index), "fa-solid fa-copy", PolicyNames.AdminOnly),
        ]),
    ];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new AdminTile("shifts.coverage", "Shifts", CoverageAsync, ShiftsPolicies.DepartmentRead, Weight: 10)
        {
            Tools = [DashboardLink with { Label = "Coverage" }, WorkloadLink],
        },
    ];

    private static async ValueTask<AdminTileValue?> CoverageAsync(IServiceProvider sp, CancellationToken ct)
    {
        var (_, total, ratio) = await sp.GetRequiredService<IShiftManagement>().GetOverallCoverageAsync(ct);
        return total == 0
            ? new AdminTileValue("—", Detail: "no scheduled slots")
            : new AdminTileValue(ratio.ToString("P0", CultureInfo.CurrentCulture), Detail: "of slots filled");
    }

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.Profile, typeof(ProfileShiftsViewComponent)),
        new(UserPartSlots.AdminDetail, typeof(ShiftSignupsViewComponent)),
    ];

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [
            new(ChromeSlots.WidgetGallery, typeof(ShiftsGalleryViewComponent)),
            new("community-activity", typeof(CommunityShiftActivityViewComponent)),
        ];

    IReadOnlyList<SectionHelpEntry> ISectionHelp.HelpEntries => Entries;

    // Read once per process: the markdown ships inside this assembly and never changes at runtime.
    private static readonly IReadOnlyList<SectionHelpEntry> Entries =
    [
        SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "Shifts", 40),
    ];

    IEnumerable<ChromeComponent> ISectionMemberDashboard.Components() =>
        [new ChromeComponent(ChromeSlots.MemberDashboard, typeof(DashboardShiftsViewComponent), Weight: 30)];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor("shifts-weekly-digest", typeof(ShiftWeeklyDigestJob), "0 9 * * 1",
            "Tells each department's coordinators, and Shifts Admins, how last week's signups went.");
    }

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
        [new("Nav_Shifts", Controller: "Shifts", Action: "Index", Policy: PolicyNames.AppAccess, Weight: 60)];

    Type IOnboardingShiftsStep.ShiftsList => typeof(OnboardingShiftsListViewComponent);

    Type ITeamShiftsParts.Box => typeof(TeamShiftsBoxViewComponent);

    Type ITeamShiftsParts.AdminRowCell => typeof(TeamAdminRowShiftsViewComponent);

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } =
    [
        new(ShiftsPermissions.Manage, "Shifts_Permission_Manage_Title", "Shifts_Permission_Manage_Blurb",
            [TeamOwner.Kind], TopLevelOnly: false, AdminRoles: [ShiftsRoles.ShiftsAdmin], typeof(ShiftsResource)),
    ];

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        // DepartmentRead below additionally admits any team coordinator.
        options.AddPolicy(ShiftsPolicies.Read, policy =>
            policy.RequireRole(ShiftsCaller.ReadRoles));

        options.AddPolicy(ShiftsManagerPolicy.Name, policy =>
            policy.RequireAuthenticatedUser().AddRequirements(new ShiftsManagerRequirement()));

        options.AddPolicy(ShiftsPolicies.Manage, policy =>
            policy.RequireRole(RoleNames.Admin, ShiftsRoles.ShiftsAdmin));

        options.AddPolicy(ShiftsPolicies.ManageVolunteers, policy =>
            policy.RequireRole(RoleNames.Admin, ShiftsRoles.ShiftsAdmin));

        // The role-or-team-coordinator disjunction lives in one handler because policy requirements AND.
        options.AddPolicy(ShiftsPolicies.DepartmentRead, policy =>
            policy.AddRequirements(new IsAnyTeamManagerOrCoordinatorRequirement()));

        options.AddPolicy(ShiftsPolicies.PrivilegedSignupApprover, policy =>
            policy.RequireRole(RoleNames.Admin, ShiftsRoles.ShiftsAdmin));
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("shifts", "Settings_TabShifts", typeof(ShiftsSettingsTabViewComponent), PolicyNames.AdminOnly),
    ];

    async ValueTask<IEnumerable<ThingsToDoEntry>> ISectionThingsToDo.EntriesAsync(
        IServiceProvider services, CancellationToken ct)
    {
        if (services.GetRequiredService<ICurrentUserContext>().UserId is not { } userId
            || !await HasSignupsAsync(services, userId, ct)
            || !await NeedsShiftInfoAsync(services, userId, ct))
        {
            return [];
        }

        var localizer = services.GetRequiredService<IStringLocalizer<SharedResource>>();

        return
        [
            new ThingsToDoEntry("shift-info", localizer["Todo_ShiftInfo_Title"].Value,
                "fa-solid fa-calendar-check", Controller: "ShiftProfile", Action: "ShiftInfo", Weight: 40)
            {
                Description = localizer["Todo_ShiftInfo_Pending"].Value,
                ActionText = localizer["Todo_ShiftInfo_Action"].Value,
            },
        ];
    }

    /// <summary>
    /// A pending signup, or a confirmed one not yet ended, while browsing is open: the same commitment the
    /// dashboard's shift cards render.
    /// </summary>
    private static async ValueTask<bool> HasSignupsAsync(IServiceProvider services, Guid userId, CancellationToken ct)
    {
        var activeEvent = await services.GetRequiredService<IBurnSettingsService>().GetActiveAsync(ct);
        if (activeEvent is null || !activeEvent.IsShiftBrowsingOpen)
        {
            return false;
        }

        var now = services.GetRequiredService<IClock>().GetCurrentInstant();
        var signups = (await services.GetRequiredService<IShiftView>().GetUserAsync(userId, ct)).Signups;

        return signups.Any(s => s.Status == SignupStatus.Pending)
               || signups.Any(s => s.Status == SignupStatus.Confirmed && s.AbsoluteEnd > now);
    }

    private static async ValueTask<bool> NeedsShiftInfoAsync(IServiceProvider services, Guid userId, CancellationToken ct)
    {
        try
        {
            var profile = await services.GetRequiredService<IShiftVolunteerProfiles>().GetShiftProfileAsync(userId, ct);
            return profile is null || profile.IsEmpty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            services.GetRequiredService<ILogger<Section>>()
                .LogError(ex, "Failed to check shift profile for ThingsToDo component, user {UserId}", userId);
            return false;
        }
    }

    IEnumerable<SearchCategory> ISearchContributor.Categories() =>
    [
        new("Shift",
            sp => sp.GetRequiredService<IStringLocalizer<ShiftsResource>>()["Shifts_Search_Category"].Value,
            "fa-solid fa-clock", typeof(ShiftsSearchResultViewComponent), SearchRotasAsync, Weight: 30),
    ];

    // Hits are rotas (named shift groupings), not individual shifts.
    private static async Task<IReadOnlyList<SearchHit>> SearchRotasAsync(
        IServiceProvider sp, string query, CancellationToken ct) =>
        [.. (await sp.GetRequiredService<IShiftService>().SearchAsync(query, int.MaxValue, ct))
            .Select(r => new SearchHit(r.RotaId, r.Name, r.Score))];
}
