using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Grants.Authorization;
using Humans.Grants.Contracts;
using Humans.Grants.Data;
using Humans.Grants.Domain;
using Humans.Grants.Services;
using Humans.Grants.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Grants.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Grants;

public sealed class Section : SectionBase, ISectionRoles, ISectionAdminNav, ISectionPolicies, IUserPart
{
    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(GrantsRoles.GrantsAdmin, "Grants Admin",
            "Grant program owners. They create grant programs, name each program's managers, and issue, revoke and resend grants on any program.",
            "fa-solid fa-gift"),
    ];

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<GrantsAdminController>("Programs", nameof(GrantsAdminController.Index), "fa-solid fa-gift", GrantProgramsPolicy.Name),
        ]),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, GrantsAuditActions>();
        services.AddSingleton<INotificationSourceContributor, GrantsNotificationSources>();
        services.AddSectionDbContext<GrantsDbContext>(sentinelTable: "grant_programs");

        services.AddSingleton<IGrantRepository, GrantRepository>();

        services.AddScoped<GrantsCaller>();
        services.AddScoped<GrantService>();
        services.AddScoped<IGrantManagement>(sp => sp.GetRequiredService<GrantService>());
        services.AddScoped<IGrantWrite>(sp => sp.GetRequiredService<GrantService>());
        services.AddScoped<IGrantService>(sp => sp.GetRequiredService<GrantService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<GrantService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<GrantService>());

        services.AddScoped<IAuthorizationHandler, GrantsPolicyHandler>();
        services.AddScoped<IAuthorizationHandler, ProgramAuthorizationHandler>();

        services.AddScoped<GrantsEmails>();
        services.AddScoped<IEmailPreviewContributor, GrantsEmailPreviews>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [GrantState.Active] = "bg-success",
            [GrantState.Expired] = "bg-secondary",
            [GrantState.Revoked] = "bg-danger",
            [GrantProgramStatus.Open] = "bg-success",
            [GrantProgramStatus.Closed] = "bg-secondary",
        });
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(GrantProgramsPolicy.Name, policy => policy.AddRequirements(new ManagesGrantsRequirement()));
        options.AddPolicy(GrantsPolicies.Read, policy =>
            policy.RequireRole(GrantsRoles.GrantsAdmin, RoleNames.Board, RoleNames.Admin));
        options.AddPolicy(GrantsPolicies.Manage, policy =>
            policy.RequireRole(GrantsRoles.GrantsAdmin, RoleNames.Admin));
    }

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.Profile, typeof(MyGrantsViewComponent), Weight: 95),
        new(UserPartSlots.AdminDetail, typeof(UserGrantsViewComponent), Weight: 95),
    ];
}
