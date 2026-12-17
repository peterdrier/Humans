using Humans.Audit.Contracts;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models.Tables;
using Humans.Gdpr.Contracts;
using Humans.Google.Contracts;
using Humans.Permissions.Contracts;
using Humans.Roles.Authorization;
using Humans.Roles.Mcp;
using Humans.Roles.Contracts;
using Humans.Roles.Data;
using Humans.Roles.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Roles.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Roles;

public sealed class Section : SectionBase, ISectionRoles, ISectionNav, ISectionAdminNav, ISectionPolicies
{
    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(RolesSystemRoles.RolesAdmin, "Roles Admin",
            "Sets up each team's coordinator role and who holds it, and can manage any team's roles. Holds no permissions itself.",
            "fa-solid fa-user-tag"),
    ];

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
        [new("Nav_Roles", Controller: "Roles", Action: "Index", Weight: 21)];

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
        [AdminGroup([AdminLink<RolesController>("Roles", nameof(RolesController.Admin), "fa-solid fa-user-tag", RolesPolicies.Read)])];

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(RolesPolicies.Read, policy => policy.RequireRole(RolesSystemRoles.RolesAdmin, RoleNames.Board, RoleNames.Admin));
        options.AddPolicy(RolesManagerPolicy.Name, policy =>
            policy.RequireAuthenticatedUser().AddRequirements(new RolesManagerRequirement()));
    }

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

        services.AddScoped<IAuthorizationHandler, RolesManagerHandler>();
        services.AddMcpServer().WithTools<RolesTool>().WithTools<RoleManagerTool>();

        services.AddSingleton<IAuditActionContributor, RolesAuditActions>();
        services.AddSectionDbContext<RolesDbContext>(sentinelTable: "role_definitions");

        services.AddSingleton<IRoleRepository, RoleRepository>();

        services.AddKeyedScoped<IRoleManagementService, RoleService>(CachingRoleService.InnerServiceKey);
        services.AddSingleton<CachingRoleService>();
        services.AddSingleton<IRoleManagementService>(sp => sp.GetRequiredService<CachingRoleService>());
        services.AddSingleton<IRoleService>(sp => sp.GetRequiredService<CachingRoleService>());
        services.AddSingleton<IRoleWrite>(sp => sp.GetRequiredService<CachingRoleService>());
        services.AddSingleton<IRoleSeeding>(sp => sp.GetRequiredService<CachingRoleService>());
        services.AddSingleton<IPermissionSource>(sp => sp.GetRequiredService<CachingRoleService>());

        // Erasure and the merge change cached rows, so the fan-outs bind to the decorator.
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingRoleService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CachingRoleService>());

        services.AddScoped<IGoogleGroupMembershipSource, RoleGoogleGroupSource>();

        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingRoleService>());
        services.AddHostedService(sp => sp.GetRequiredService<CachingRoleService>());
    }
}
