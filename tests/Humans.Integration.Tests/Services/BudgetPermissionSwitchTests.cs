using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Budget.Contracts;
using Humans.Integration.Tests.Infrastructure;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// Budget.Manage, granted by the department's coordinator role in Roles, reaches exactly the department and its
/// sub-teams that Teams' budget-coordinator read names, for the seeded coordinator and a plain volunteer.
/// </summary>
public class BudgetPermissionSwitchTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Manage_RolesCoordinator_MatchesBudgetTeams()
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
            var before = (await teams.GetEffectiveBudgetCoordinatorTeamIdsAsync(userId)).ToHashSet();
            checkedHolding |= before.Count > 0;

            foreach (var team in activeTeams)
            {
                (await permissions.HoldsAsync(userId, BudgetPermissions.Manage, new Owner(TeamOwner.Kind, team.Id)))
                    .Should().Be(before.Contains(team.Id), $"Budget.Manage on {team.Name}");
            }

            (await permissions.GetOwnersOfAsync(userId, BudgetPermissions.Manage)).Count
                .Should().Be(activeTeams.Count(t => before.Contains(t.Id)));
        }

        checkedHolding.Should().BeTrue("the coordinator persona must coordinate a department, or the comparison proves nothing");
    }
}
