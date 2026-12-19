using System.Reflection;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Permissions.Controllers;
using Humans.Permissions.Models;
using Humans.Permissions.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace Humans.Permissions.Tests;

public sealed class PermissionsControllerTests
{
    private static readonly Guid Production = Guid.NewGuid();
    private static readonly Guid Cantina = Guid.NewGuid();
    private static readonly Guid Art = Guid.NewGuid();

    private static readonly Guid AdminUser = Guid.NewGuid();
    private static readonly Guid ProdCoordinator = Guid.NewGuid();
    private static readonly Guid ArtPlanner = Guid.NewGuid();

    [HumansFact]
    public void Controller_RequiresPermissionsReadPolicy()
    {
        var authorize = typeof(PermissionsController).GetCustomAttributes<AuthorizeAttribute>(inherit: false);

        authorize.Should().ContainSingle(a => string.Equals(a.Policy, PermissionsPolicies.Read, StringComparison.Ordinal));
    }

    [HumansFact]
    public async Task Admin_OwnerFilter_IncludesInheritedGrants()
    {
        var controller = BuildController();

        var model = (PermissionsAdminViewModel)((ViewResult)await controller.Admin(permission: null, ownerId: Cantina, userId: null)).Model!;

        model.Grants.Select(g => g.UserId).Should().Equal(AdminUser, ProdCoordinator);
        model.GlobalHolderCount.Should().Be(1);
        model.ScopedGrantCount.Should().Be(2);
    }

    [HumansFact]
    public async Task Admin_UserFilter_CollectsEffectivePermissions()
    {
        var controller = BuildController();

        var model = (PermissionsAdminViewModel)((ViewResult)await controller.Admin(permission: null, ownerId: null, userId: ProdCoordinator)).Model!;

        model.Grants.Should().ContainSingle(g => g.UserId == ProdCoordinator);
        model.SelectedUserPermissions.Should().Equal("Budget.Manage", "Shifts.Manage");
    }

    [HumansFact]
    public async Task Admin_PermissionFilter_MatchesOnlyHoldersOfKey()
    {
        var controller = BuildController();

        var model = (PermissionsAdminViewModel)((ViewResult)await controller.Admin(permission: "Budget.Manage", ownerId: null, userId: null)).Model!;

        model.Grants.Select(g => g.UserId).Should().Equal(AdminUser, ProdCoordinator);
    }

    private static PermissionsController BuildController()
    {
        var overview = new PermissionOverview(
            Catalog:
            [
                new("Budget.Manage", "Edit budget", "", ["Team"], true, ["Admin"], 1, 1),
                new("Shifts.Manage", "Manage shifts", "", ["Team"], false, ["Admin"], 1, 2),
            ],
            Grants:
            [
                new(AdminUser, IsGlobal: true, Owner: null, OwnerName: null, [], IsCoordinator: false,
                    ["Budget.Manage", "Shifts.Manage"], "System role: Admin"),
                new(ProdCoordinator, IsGlobal: false, new Owner("Team", Production), "Production",
                    [new OwnerSummary(Cantina, "Production › Cantina")], IsCoordinator: true,
                    ["Budget.Manage", "Shifts.Manage"], "Role: Coordinator"),
                new(ArtPlanner, IsGlobal: false, new Owner("Team", Art), "Art",
                    [], IsCoordinator: false, ["Shifts.Manage"], "Role: Shift planner"),
            ],
            Owners:
            [
                new(Production, "Production"),
                new(Cantina, "Production › Cantina"),
                new(Art, "Art"),
            ]);

        return new PermissionsController(new StubOverview(overview), Substitute.For<IUserService>());
    }

    private sealed class StubOverview(PermissionOverview overview) : IPermissionOverviewService
    {
        public Task<PermissionOverview> GetOverviewAsync(CancellationToken ct = default) =>
            Task.FromResult(overview);
    }
}
