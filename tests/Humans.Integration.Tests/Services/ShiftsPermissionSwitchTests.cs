using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Integration.Tests.Infrastructure;
using Humans.Permissions.Contracts;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// Shifts.Manage, granted by the department's coordinator role in Roles, reaches exactly the teams Teams names the
/// user coordinator of and their sub-teams, for the seeded coordinator and a plain volunteer on every active team.
/// </summary>
public class ShiftsPermissionSwitchTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Manage_RolesCoordinator_MatchesCoordinatorReach()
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
            var coordinated = await teams.GetUserCoordinatedTeamIdsAsync(userId);
            checkedHolding |= coordinated.Count > 0;

            foreach (var team in activeTeams)
            {
                var before = coordinated.Contains(team.Id)
                             || (team.ParentTeamId is { } parentId && coordinated.Contains(parentId));
                var owner = new Owner(TeamOwner.Kind, team.Id);

                (await permissions.HoldsAsync(userId, ShiftsPermissions.Manage, owner))
                    .Should().Be(before, $"Shifts.Manage on {team.Name}");
            }

            (await permissions.GetOwnersOfAsync(userId, ShiftsPermissions.Manage)).Count
                .Should().Be(activeTeams.Count(t => coordinated.Contains(t.Id)
                    || (t.ParentTeamId is { } p && coordinated.Contains(p))));
        }

        checkedHolding.Should().BeTrue("the coordinator persona must coordinate a team, or the comparison proves nothing");
    }
}
