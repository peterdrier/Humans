using Humans.Audit.Contracts;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.EarlyEntry.Contracts;
using Humans.EarlyEntry.Models;
using Humans.EarlyEntry.Services;
using Humans.EarlyEntry.ViewComponents;
using Humans.Permissions.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.EarlyEntry.Controllers;

namespace Humans.EarlyEntry;

public sealed class Section : SectionBase, ISectionRoles, ISectionAdminNav, ISectionPolicies, IUserPart, ISectionPermissions
{
    public override string DisplayName => "Early Entry";

    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(EarlyEntryRoles.EarlyEntryAdmin, "Early Entry Admin",
            "Gatekeepers before the gate. They grant, edit and revoke early-entry passes across every team that opens early, so build crews arrive when the plan says.",
            "fa-solid fa-door-open",
            FormerNames: ["EETeamAdmin"]),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        // Scoped and uncached: fresh every request, so no contributing section has to evict anything.
        services.AddScoped<IEarlyEntryService, EarlyEntryService>();
        services.AddScoped<EarlyEntryRosterXlsxBuilder>();
        services.AddSingleton<IAuditActionContributor, EarlyEntryAuditActions>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [EarlyEntryFlag.MultipleSources] = "bg-warning text-dark",
        });
    }

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } = [EarlyEntryPolicies.RosterPermission];

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(EarlyEntryPolicies.Roster, policy =>
            policy.AddRequirements(new PermissionRequirement(EarlyEntryPolicies.RosterPermission)));
        options.AddPolicy(EarlyEntryPolicies.Manage, policy =>
            policy.RequireRole(RoleNames.Admin, EarlyEntryRoles.EarlyEntryAdmin));
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<EarlyEntryRosterController>("Early entry", nameof(EarlyEntryRosterController.Index), "fa-solid fa-door-open", EarlyEntryPolicies.Roster),
        ]),
    ];

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.ProfileSidebar, typeof(EarlyEntryCardViewComponent)),
    ];
}
