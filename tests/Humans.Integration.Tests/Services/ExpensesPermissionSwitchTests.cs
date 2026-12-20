using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Expenses.Contracts;
using Humans.Integration.Tests.Infrastructure;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// Expenses.Manage, granted by the department's coordinator role in Roles, reaches exactly the teams Teams'
/// coordinator check names, for the seeded coordinator and a plain volunteer on every active team.
/// </summary>
public class ExpensesPermissionSwitchTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Manage_RolesCoordinator_MatchesCoordinatorCheck()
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
        var activeTeams = (await teams.GetTeamsAsync()).Values.Where(t => t.IsActive).ToList();
        var checkedHolding = false;

        foreach (var userId in people)
        {
            var before = 0;
            foreach (var team in activeTeams)
            {
                var coordinates = await teams.IsUserCoordinatorOfTeamAsync(team.Id, userId);
                before += coordinates ? 1 : 0;
                (await permissions.HoldsAsync(userId, ExpensesPermissions.Manage, new Owner(TeamOwner.Kind, team.Id)))
                    .Should().Be(coordinates, $"Expenses.Manage on {team.Name}");
            }

            checkedHolding |= before > 0;
            (await permissions.GetOwnersOfAsync(userId, ExpensesPermissions.Manage)).Count.Should().Be(before);
        }

        checkedHolding.Should().BeTrue("the coordinator persona must coordinate a team, or the comparison proves nothing");
    }
}
