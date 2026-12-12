using Humans.Base.Interfaces;
using Humans.Permissions.Authorization;
using Humans.Permissions.Contracts;
using Humans.Permissions.Controllers;
using Humans.Permissions.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Permissions;

public sealed class Section : SectionBase, ISectionAdminNav
{
    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
        [AdminGroup([AdminLink<PermissionsController>("Permissions", nameof(PermissionsController.Admin), "fa-solid fa-shield-halved", PermissionsPolicies.Read)])];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<PermissionHolders>();
        services.AddScoped<PermissionService>();
        services.AddScoped<IPermissionService>(sp => sp.GetRequiredService<PermissionService>());
        services.AddScoped<IPermissionLookup>(sp => sp.GetRequiredService<PermissionService>());
        services.AddScoped<IPermissionOverviewService, PermissionOverviewService>();
        services.AddScoped<IAuthorizationHandler, PermissionHandler>();
    }
}
