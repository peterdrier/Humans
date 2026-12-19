using Humans.Users.Contracts;
using Humans.Auth.Contracts;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Teams.Services;

internal sealed class TeamsNotificationMeters(
    ITeamManagementService teamService,
    IStringLocalizer<TeamsResource> localizer,
    ISystemRoleService roles,
    IUserService users) : INotificationMeterContributor
{
    public async Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(Guid viewerId, CancellationToken ct = default)
    {
        var teams = await teamService.GetTeamsAsync(ct);
        var admin = await roles.IsUserAdminAsync(viewerId, ct);
        var result = new List<NotificationMeter>();
        foreach (var team in teams.Values.Where(team => team.IsActive && team.PendingRequestCount > 0))
        {
            var coordinators = await TeamService.GetCoordinatorsAsync(teams, team.Id, users, ct);
            var coordinator = coordinators.Any(person => person.Id == viewerId);
            if (!coordinator && !(admin && coordinators.Count == 0)) continue;
            var requests = await teamService.GetPendingRequestsForTeamAsync(team.Id, ct);
            if (requests.Count == 0) continue;
            result.Add(new NotificationMeter
            {
                Title = localizer["Teams_Meter_JoinRequestsPending"] + " - " + team.Name,
                Count = requests.Count,
                ActionUrl = $"/Teams/{team.Slug}/Members",
                Audience = coordinator ? localizer["Teams_Work_Coordinator"] : localizer["Teams_Meter_AudienceAdmin"],
                Priority = 5,
                PromptKeys = coordinator ? requests.Select(request =>
                    (TeamsNotificationSources.TeamJoinRequestSubmitted.Name, TeamsNotificationSources.Key(request.Id))).ToList() : [],
            });
        }
        return result;
    }
}
