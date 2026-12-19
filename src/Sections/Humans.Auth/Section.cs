using Humans.Auth.Authorization;
using Humans.Auth.Contracts;
using Humans.Auth.Data;
using Humans.Auth.Models;
using Humans.Auth.Services;
using Humans.Auth.Services.Demo;
using Humans.Auth.ViewComponents;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Demo;
using Humans.Base.Extensions;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Humans.Permissions.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Base.Models;
using Humans.Base.Models.Tables;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;
using Humans.Auth.Controllers;

namespace Humans.Auth;

public sealed class Section :
    SectionBase,
    ISectionAccessMatrix,
    ISectionHelp,
    ISectionAdminNav,
    ISectionBackfills,
    ISectionRoles,
    IUserPart
{
    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "SystemRoles",
            SectionName = "System Roles",
            Order = 91,
            Roles = ["Board", "UsersAdmin", "Admin"],
            Features =
            [
                Of("View system roles", ("Board", Allowed), ("UsersAdmin", Allowed), ("Admin", Allowed)),
                Of("Assign or revoke system roles", ("Board", Denied), ("UsersAdmin", Allowed), ("Admin", Allowed)),
            ],
        },
    ];

    IReadOnlyList<SectionHelpEntry> ISectionHelp.HelpEntries => HelpEntries;

    // Read once per process: the markdown ships inside this assembly and never changes at runtime.
    private static readonly IReadOnlyList<SectionHelpEntry> HelpEntries =
        [SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "SystemRoles", 82)];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [RoleTerm.Active] = "bg-success",
            [RoleTerm.Ended] = "bg-secondary",
        });

        services.AddSingleton<IAuditActionContributor, AuthAuditActions>();
        services.AddSingleton<INotificationSourceContributor, AuthNotificationSources>();
        services.AddSectionDbContext<AuthDbContext>(sentinelTable: "role_assignments");

        // Composed from every section's ISectionRoles (registered by discovery); throws on a duplicate name.
        services.AddSingleton(sp => new RoleCatalog(sp.GetServices<ISectionRoles>()));

        services.AddSingleton<ISystemRoleRepository, SystemRoleRepository>();

        // IUserDataContributor and IUserMerge reach the undecorated inner through the unkeyed concrete, which
        // forwards to this keyed registration, so there is only one inner instance.
        services.AddKeyedScoped<ISystemRoleManagement, SystemRoleService>(
            CachingSystemRoleService.InnerServiceKey);
        services.AddScoped<SystemRoleService>(sp =>
            (SystemRoleService)sp.GetRequiredKeyedService<ISystemRoleManagement>(
                CachingSystemRoleService.InnerServiceKey));
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<SystemRoleService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<SystemRoleService>());

        services.AddSingleton<CachingSystemRoleService>();
        services.AddSingleton<ISystemRoleManagement>(sp =>
            sp.GetRequiredService<CachingSystemRoleService>());
        services.AddSingleton<ISystemRoleService>(sp =>
            sp.GetRequiredService<ISystemRoleManagement>());
        services.AddSingleton<ISystemRoleWrite>(sp =>
            sp.GetRequiredService<ISystemRoleManagement>());
        services.AddSingleton<ICacheStats>(sp =>
            sp.GetRequiredService<CachingSystemRoleService>());
        services.AddSingleton<ICacheStats>(sp =>
            sp.GetRequiredService<CachingSystemRoleService>().RolePermissionStats);
        services.AddSingleton<IPermissionSource>(sp =>
            sp.GetRequiredService<CachingSystemRoleService>());
        services.AddHostedService(sp => sp.GetRequiredService<CachingSystemRoleService>());

        services.AddSingleton<IAuthorizationHandler, SystemRoleAuthorizationHandler>();

        services.AddDemoStory<AuthDemoStory>(configuration);

        services.AddScoped<ISignInLinkUrlBuilder, SignInLinkUrlBuilder>();
        services.AddScoped<ISignInLinkRateLimiter, SignInLinkRateLimiter>();
        services.AddScoped<ISignInLinkService, SignInLinkService>();

        services.AddScoped<AuthEmails>();
        services.AddScoped<IEmailPreviewContributor, AuthEmailPreviews>();

        services.AddSingleton<AuthMetricsService>();
        services.AddHostedService(sp => sp.GetRequiredService<AuthMetricsService>());
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        new("Users", [
            AdminLink<SystemRolesController>("Roles", nameof(SystemRolesController.Roles), "fa-solid fa-id-badge", UsersPolicies.Read, weight: 10),
            AdminLink<SystemRolePermissionsController>("Role permissions", nameof(SystemRolePermissionsController.Index), "fa-solid fa-key", PolicyNames.AdminOnly, weight: 11),
        ]),
    ];

    internal const string RoleRenamesKey = "auth.role-renames";
    internal const string EndRetiredRolesKey = "auth.end-retired-roles";

    IEnumerable<Backfill> ISectionBackfills.Backfills() =>
    [
        new(RoleRenamesKey, "Auth",
            "Rewrite system roles stored under a former role name (HumanAdmin, CampAdmin, TicketAdmin, VolunteerCoordinator, EETeamAdmin, ConsentCoordinator) to the current name",
            "RoleDefinition.FormerNames on each renamed role and the former-name reads in SystemRoleService",
            StatusAsync, ApplyAsync),
        new(EndRetiredRolesKey, "Auth",
            "End active system roles stored under a name no section declares any more (ShiftsNoInfo, NoInfoAdmin), auditing each as revoked",
            "SystemRoleService.EndRetiredRolesAsync and GetActiveRowsUnderRetiredNamesAsync",
            RetiredStatusAsync, RetiredApplyAsync),
    ];

    private static async Task<BackfillStatus> StatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["User", "Stored role", "Current role", "Valid to"],
            [.. (await sp.GetRequiredService<SystemRoleService>().GetRowsUnderFormerNamesAsync(ct))
                .Select(r => (IReadOnlyList<string>)
                [
                    r.UserId.ToString(), r.StoredName, r.CurrentName, r.ValidTo.ToIso8601() ?? "open",
                ])]);

    private static Task<int> ApplyAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct) =>
        sp.GetRequiredService<SystemRoleService>().RewriteFormerNamesAsync(ct);

    private static async Task<BackfillStatus> RetiredStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["User", "Stored role", "Valid from"],
            [.. (await sp.GetRequiredService<SystemRoleService>().GetActiveRowsUnderRetiredNamesAsync(ct))
                .Select(r => (IReadOnlyList<string>)[r.UserId.ToString(), r.RoleName, r.ValidFrom.ToIso8601()])]);

    private static Task<int> RetiredApplyAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct) =>
        sp.GetRequiredService<SystemRoleService>().EndRetiredRolesAsync(actorUserId, ct);

    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(RoleNames.Board, "Board",
            "Elected stewards of the collective. They guide strategy, approve tier applications, and make the big decisions so the rest of us can focus on making things happen.",
            "fa-solid fa-crown"),
        new(RoleNames.Admin, "Admin",
            "The ones who keep the lights on. Full system access, all the keys, all the responsibility. When something breaks at 3am, these are the humans who fix it.",
            "fa-solid fa-gear"),
    ];

    IEnumerable<UserPart> IUserPart.Parts() =>
        [new(UserPartSlots.AdminDetail, typeof(SystemRolesCardViewComponent), Weight: 50)];
}
