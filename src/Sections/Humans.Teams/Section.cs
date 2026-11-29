using Humans.Permissions.Contracts;
using Humans.Roles.Contracts;
using System.Globalization;
using Humans.Base.Models.Tables;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models;
using Humans.EarlyEntry.Contracts;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Google.Contracts;
using Humans.Issues.Contracts;
using Humans.Teams.Authorization;
using Humans.Teams.Contracts;
using Humans.Teams.Data;
using Humans.Teams.Services;
using Humans.Teams.Services.Demo;
using Humans.Base.Demo;
using Humans.Teams.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;
using Humans.Audit.Contracts;
using SlotPriority = Humans.Teams.Contracts.SlotPriority;
using RolePeriod = Humans.Teams.Contracts.RolePeriod;

namespace Humans.Teams;

public sealed class Section :
    SectionBase,
    IIssueQueueOwner,
    ISectionRoles,
    ISectionAccessMatrix,
    ISectionAdminTiles,
    ISectionChrome,
    ISectionDataMigrations,
    ISectionHelp,
    ISectionJobs,
    ISectionNav,
    ISectionPermissions,
    ISectionPolicies,
    ISearchContributor,
    IUserPart
{
    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.WidgetGallery, typeof(TeamsGalleryViewComponent))];

    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(TeamsRoles.TeamsAdmin, "Teams Admin",
            "Architects of collaboration. They organize the working groups, provision resources, and make sure every team has what it needs to thrive.",
            "fa-solid fa-people-group"),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [SlotPriority.None] = "bg-light text-dark",
            [SlotPriority.Critical] = "bg-danger",
            [SlotPriority.Important] = "bg-warning text-dark",
            [SlotPriority.NiceToHave] = "bg-secondary",

            [RolePeriod.YearRound] = "bg-light text-dark",
            [RolePeriod.Build] = "bg-info",
            [RolePeriod.Event] = "bg-success",
            [RolePeriod.Strike] = "bg-secondary",
        });

        services.AddSingleton<IAuditActionContributor, TeamsAuditActions>();
        services.AddSingleton<INotificationSourceContributor, TeamsNotificationSources>();
        services.AddScoped<INotificationMeterContributor, TeamsNotificationMeters>();
        services.AddSectionDbContext<TeamsDbContext>(sentinelTable: "teams");

        services.AddSingleton<ITeamRepository, TeamRepository>();

        services.AddKeyedScoped<ITeamManagementService, TeamService>(CachingTeamService.InnerServiceKey);
        services.AddKeyedScoped<IUserMerge, TeamService>(CachingTeamService.InnerServiceKey);
        services.AddScoped<TeamService>(sp =>
            (TeamService)sp.GetRequiredKeyedService<ITeamManagementService>(CachingTeamService.InnerServiceKey));
        services.AddScoped<IGoogleGroupMembershipSource>(sp => sp.GetRequiredService<TeamService>());
        services.AddScoped<IGoogleDriveAccessSource, TeamDriveAccessSource>();
        services.AddScoped<IEarlyEntryProvider>(sp => sp.GetRequiredService<TeamService>());

        services.AddSingleton<CachingTeamService>();
        services.AddSingleton<ITeamManagementService>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<ITeamManagement>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<ITeamService>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<ITeamWrite>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<ITeamSeeding>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<IUserMerge>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<IEntityNameContributor>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<IOwnerKind>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<IRoleOwner>(sp => sp.GetRequiredService<CachingTeamService>());
        services.AddSingleton<IPermissionSource>(sp => sp.GetRequiredService<CachingTeamService>());

        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingTeamService>());

        services.AddHostedService(sp => sp.GetRequiredService<CachingTeamService>());

        services.AddScoped<ITeamPageService, TeamPageService>();

        services.AddDemoStory<TeamsDemoStory>(configuration);

        services.AddScoped<ITeamMessageOptionsProvider, TeamMessageOptionsProvider>();

        services.AddScoped<TeamsEmails>();
        services.AddScoped<IEmailPreviewContributor, TeamsEmailPreviews>();

        services.AddScoped<ISystemTeamSync, SystemTeamSyncJob>();


        services.AddSingleton<TeamsMetricsService>();
        services.AddHostedService(sp => sp.GetRequiredService<TeamsMetricsService>());
    }

    internal const string RetireGovernanceBodiesKey = "teams.retire-governance-bodies";
    internal const string RemoveGovernanceBodyRolesKey = "teams.remove-governance-body-roles";
    internal const string MoveRolesKey = "teams.move-roles";

    IEnumerable<DataMigration> ISectionDataMigrations.Migrations() =>
    [
        new(RetireGovernanceBodiesKey, "Teams",
            "Deactivate the Asociados, Colaboradores and Board teams, ending their memberships, now that Governance runs those bodies",
            "The three governance system teams, when their rows are deleted",
            RetireGovernanceBodiesStatusAsync,
            (sp, actorUserId, ct) => sp.GetRequiredService<ITeamManagementService>().RetireGovernanceBodyTeamsAsync(actorUserId, ct)),
        new(RemoveGovernanceBodyRolesKey, "Teams",
            "Delete the role slots left on the Asociados, Colaboradores and Board teams, so the teams themselves can be deleted",
            "The three governance system teams' role slots, when their rows are deleted",
            RemoveGovernanceBodyRolesStatusAsync,
            (sp, actorUserId, ct) => sp.GetRequiredService<ITeamManagementService>().RemoveGovernanceBodyRolesAsync(actorUserId, ct)),
        new(MoveRolesKey, "Teams",
            "Move each active team's old roles and their holders to Roles, deleting each role's old rows once it lands",
            "The old team roles pages, their fallbacks and this migration at the checkpoint; then team_role_definitions and team_role_assignments",
            MoveRolesStatusAsync,
            (sp, actorUserId, ct) => sp.GetRequiredService<ITeamManagementService>().MoveRolesAsync(actorUserId, ct)),
    ];

    private static async Task<DataMigrationStatus> MoveRolesStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["Team", "Role", "Person", "Waiting on"],
            [.. (await sp.GetRequiredService<ITeamManagementService>().GetRoleMoveRowsAsync(ct))
                .Select(r => (IReadOnlyList<string>)[r.Team, r.Role, r.Person, r.Note])]);

    private static async Task<DataMigrationStatus> RemoveGovernanceBodyRolesStatusAsync(IServiceProvider sp, CancellationToken ct)
    {
        var teams = sp.GetRequiredService<ITeamManagementService>();
        var rows = new List<IReadOnlyList<string>>();
        foreach (var teamId in TeamService.GovernanceBodyTeamIds)
        {
            foreach (var role in await teams.GetRoleDefinitionsAsync(teamId, ct))
                rows.Add([role.TeamName, role.Name, role.Assignments.Count(a => a.AssignedUserId is not null).ToString(CultureInfo.InvariantCulture)]);
        }

        return new(["Team", "Role", "Filled slots"], rows);
    }

    private static async Task<DataMigrationStatus> RetireGovernanceBodiesStatusAsync(IServiceProvider sp, CancellationToken ct)
    {
        var teams = sp.GetRequiredService<ITeamService>();
        var rows = new List<IReadOnlyList<string>>();
        foreach (var teamId in TeamService.GovernanceBodyTeamIds)
        {
            if (await teams.GetTeamAsync(teamId, ct) is { IsActive: true } team)
                rows.Add([team.Name, team.Members.Count.ToString(CultureInfo.InvariantCulture)]);
        }

        return new(["Team", "Active members"], rows);
    }

    string IIssueQueueOwner.QueueKey => "Teams";

    string IIssueQueueOwner.AreaLabelResourceKey => "Issues_Area_Teams";

    IReadOnlyList<string> IIssueQueueOwner.PathSegments => ["teams"];

    IReadOnlyList<string> IIssueQueueOwner.OwningRoles => [TeamsRoles.TeamsAdmin];

    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "Teams",
            SectionName = "Teams",
            Order = 20,
            Roles = ["Volunteer", "Coordinator", "Board", "TeamsAdmin"],
            Features =
            [
                Of("View teams & join", ("Volunteer", Allowed), ("Coordinator", Allowed), ("Board", Allowed), ("TeamsAdmin", Allowed)),
                Of("View team details", ("Volunteer", Allowed), ("Coordinator", Allowed), ("Board", Allowed), ("TeamsAdmin", Allowed)),
                Of("Manage members", ("Volunteer", Denied), ("Coordinator", Allowed), ("Board", Denied), ("TeamsAdmin", Allowed)),
                Of("Manage roles", ("Volunteer", Denied), ("Coordinator", Allowed), ("Board", Denied), ("TeamsAdmin", Allowed)),
                Of("Create teams", ("Volunteer", Denied), ("Coordinator", Denied), ("Board", Denied), ("TeamsAdmin", Allowed)),
                Of("Delete teams", ("Volunteer", Denied), ("Coordinator", Denied), ("Board", Denied), ("TeamsAdmin", Denied)),
                Of("Google resource sync", ("Volunteer", Denied), ("Coordinator", Denied), ("Board", Denied), ("TeamsAdmin", Limited)),
            ]
        }
    ];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new AdminTile("teams.total", "Teams", "fa-solid fa-people-group", TotalAsync, Weight: 90)
    ];

    private static async ValueTask<AdminTileValue?> TotalAsync(IServiceProvider sp, CancellationToken ct)
    {
        var count = (await sp.GetRequiredService<ITeamService>().GetTeamsAsync(ct)).Count;
        return new AdminTileValue(count.ToString(CultureInfo.CurrentCulture));
    }

    IReadOnlyList<SectionHelpEntry> ISectionHelp.HelpEntries => Entries;

    // Read once: the markdown is embedded in this assembly and never changes at runtime.
    private static readonly IReadOnlyList<SectionHelpEntry> Entries =
    [
        SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "Teams", 10),
    ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        // ISystemTeamSync returns a report, so it can't implement IRecurringJob. Disable it without a redeploy by setting
        // its service mode to "None" in Admin/SyncSettings.
        yield return new RecurringJobDescriptor("teams-system-sync", typeof(ISystemTeamSync), "0 * * * *");
    }

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
        [new("Nav_Teams", Controller: "Team", Action: "Index", Weight: 20)];

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(TeamsPolicies.Read, policy =>
            policy.RequireRole(TeamsRoles.TeamsAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(TeamsPolicies.Manage, policy =>
            policy.RequireRole(TeamsRoles.TeamsAdmin, RoleNames.Admin));
    }

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } =
        [TeamPermissionRequirements.ManagePermission, TeamPermissionRequirements.EarlyEntryPermission];

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.Profile, typeof(TeamMessageButtonsViewComponent), Weight: 200),
    ];

    IEnumerable<SearchCategory> ISearchContributor.Categories() =>
    [
        new("Team",
            sp => sp.GetRequiredService<IStringLocalizer<TeamsResource>>()["Teams_Search_Category"].Value,
            "fa-solid fa-users", typeof(TeamsSearchResultViewComponent), SearchTeamsAsync, Weight: 10),
    ];

    private static async Task<IReadOnlyList<SearchHit>> SearchTeamsAsync(
        IServiceProvider sp, string query, CancellationToken ct) =>
        [.. (await sp.GetRequiredService<ITeamService>().SearchAsync(query, int.MaxValue, ct))
            .Select(t => new SearchHit(t.TeamId, t.Name, t.Score))];
}
