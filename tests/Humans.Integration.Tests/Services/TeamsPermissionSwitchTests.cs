using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// Teams.Manage and EarlyEntry.Manage, granted by the department's coordinator role in Roles, reach exactly the teams
/// Teams' coordinator check names, for the seeded coordinator and a plain volunteer on every active team.
/// </summary>
public class TeamsPermissionSwitchTests(HumansTestDatabase database) : IntegrationTestBase(database)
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
            foreach (var team in activeTeams)
            {
                var coordinates = await teams.IsUserCoordinatorOfTeamAsync(team.Id, userId);
                checkedHolding |= coordinates;
                (await permissions.HoldsAsync(userId, TeamsPermissions.Manage, TeamOwner.Of(team.Id)))
                    .Should().Be(coordinates, $"Teams.Manage on {team.Name}");
                (await permissions.HoldsAsync(userId, TeamsPermissions.EarlyEntry, TeamOwner.Of(team.Id)))
                    .Should().Be(coordinates, $"EarlyEntry.Manage on {team.Name}");
            }
        }

        checkedHolding.Should().BeTrue("the coordinator persona must coordinate a team, or the comparison proves nothing");
    }
}
