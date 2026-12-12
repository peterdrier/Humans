using System.Reflection;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Auth.Controllers;
using Humans.Auth.Services;
using Humans.Auth.Tests.Infrastructure;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using NSubstitute;

namespace Humans.Auth.Tests.Controllers;

/// <summary>The write's own rules (which roles carry keys, audit) are <c>SystemRoleServiceTests</c>'.</summary>
public sealed class SystemRolePermissionsControllerTests
{
    private static readonly Guid ActorId = Guid.NewGuid();

    private readonly ISystemRoleManagement _roles = Substitute.For<ISystemRoleManagement>();

    // AdminOnly is Shell's RequireRole(Admin): a role check, never a permission Admin could tick onto another role.
    [HumansFact]
    public void Controller_RequiresAdminOnlyPolicy()
    {
        var authorize = typeof(SystemRolePermissionsController).GetCustomAttributes<AuthorizeAttribute>(inherit: false);

        authorize.Should().ContainSingle(a => string.Equals(a.Policy, PolicyNames.AdminOnly, StringComparison.Ordinal));
        typeof(SystemRolePermissionsController).GetMethods()
            .Should().NotContain(m => m.GetCustomAttributes<AuthorizeAttribute>().Any() || m.GetCustomAttributes<AllowAnonymousAttribute>().Any());
    }

    [HumansFact]
    public async Task Save_RoleCarryingNoKeys_NotFound()
    {
        var result = await BuildController().Save(RoleNames.Board, ["EarlyEntry.Roster"]);

        result.Should().BeOfType<NotFoundResult>();
    }

    [HumansFact]
    public async Task Index_RoleCarryingNoKeys_NotFound()
    {
        var result = await BuildController().Index(RoleNames.Board);

        result.Should().BeOfType<NotFoundResult>();
    }

    private SystemRolePermissionsController BuildController()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, ActorId.ToString())], "test"));
        var http = new DefaultHttpContext { User = principal };
        return new SystemRolePermissionsController(
            Substitute.For<IUserService>(), _roles, TestRoles.Catalog(), [], Substitute.For<IStringLocalizerFactory>())
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
        };
    }
}
