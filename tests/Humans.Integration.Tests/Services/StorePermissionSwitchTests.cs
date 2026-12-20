using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Integration.Tests.Infrastructure;
using Humans.Permissions.Contracts;
using Humans.Store.Contracts;
using Humans.Teams.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// Store.Manage, granted by the department's coordinator role in Roles, is held on exactly the departments Teams'
/// coordinator check names, for the seeded coordinator and a plain volunteer.
/// </summary>
public class StorePermissionSwitchTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Manage_RolesCoordinator_MatchesDepartmentCheck()
    {
        // The coordinator persona seeds a department it coordinates and a sub-team below it.
        var people = new[]
        {
            await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Coordinator),
            await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer),
        };

        using var scope = Factory.Services.CreateScope();
        var teams = scope.ServiceProvider.GetRequiredService<ITeamService>();
        var permissions = scope.ServiceProvider.GetRequiredService<IPermissionLookup>();
        var departments = (await teams.GetTeamsAsync()).Values
            .Where(t => t.IsActive && !t.IsSystemTeam && t.ParentTeamId is null)
            .ToList();
        var checkedHolding = false;

        foreach (var userId in people)
        {
            foreach (var team in departments)
            {
                var manages = await teams.IsUserCoordinatorOfTeamAsync(team.Id, userId);
                checkedHolding |= manages;
                (await permissions.HoldsAsync(userId, StorePermissions.Manage, new Owner(TeamOwner.Kind, team.Id)))
                    .Should().Be(manages, $"Store.Manage on {team.Name}");
            }
        }

        checkedHolding.Should().BeTrue("the coordinator persona must manage a department, or the comparison proves nothing");
    }
}
