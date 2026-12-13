using Humans.Auth.Contracts;
using Humans.Base;
using Humans.Camps.Contracts;
using Humans.Teams.Contracts;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Tickets.Services;

internal sealed class OnsiteRosterService : IOnsiteRosterService
{
    private readonly ITicketService _participations;
    private readonly ICampService _camps;
    private readonly ITeamService _teams;
    private readonly ISystemRoleService _roles;
    private readonly IStringLocalizer<SharedResource> _sharedLocalizer;

    public OnsiteRosterService(
        ITicketService participations,
        ICampService camps,
        ITeamService teams,
        ISystemRoleService roles,
        IStringLocalizer<SharedResource> sharedLocalizer)
    {
        _participations = participations;
        _camps = camps;
        _teams = teams;
        _roles = roles;
        _sharedLocalizer = sharedLocalizer;
    }

    public async Task<OnsiteRosterResult> GetRosterAsync(
        Guid eventSettingsId,
        string? campFilter,
        string? teamFilter,
        string? roleFilter,
        CancellationToken ct = default)
    {
        var onsite = (await _participations.GetAllParticipationsAsync(ct))
            .Where(p => p.EventSettingsId == eventSettingsId && p.OnsiteSince is not null)
            .ToList();
        if (onsite.Count == 0)
            return new OnsiteRosterResult([], [], [], []);

        var onsiteIds = onsite.Select(o => o.UserId).ToHashSet();

        var campNamesByUserId = await BuildCampNamesAsync(eventSettingsId, onsiteIds, ct);
        var teamNamesByUserId = await BuildTeamNamesAsync(onsiteIds, ct);
        var roleNamesByUserId = await BuildRoleNamesAsync(onsiteIds, ct);

        IEnumerable<(EventParticipationInfo Row, IReadOnlyList<string> Camps,
            IReadOnlyList<string> Teams, IReadOnlyList<string> Roles)> joined = onsite
            .Select(o => (
                Row: o,
                Camps: NamesFor(campNamesByUserId, o.UserId),
                Teams: NamesFor(teamNamesByUserId, o.UserId),
                Roles: NamesFor(roleNamesByUserId, o.UserId)));

        if (!string.IsNullOrWhiteSpace(campFilter))
            joined = joined.Where(x => x.Camps.Contains(campFilter, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(teamFilter))
            joined = joined.Where(x => x.Teams.Contains(teamFilter, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(roleFilter))
            joined = joined.Where(x => x.Roles.Contains(roleFilter, StringComparer.OrdinalIgnoreCase));

        var rows = joined
            .Select(x => new OnsiteRosterRow(
                x.Row.UserId,
                x.Row.OnsiteSince!.Value,
                x.Camps,
                x.Teams,
                x.Roles))
            .ToList();

        var availableCamps = DistinctNames(campNamesByUserId);
        var availableTeams = DistinctNames(teamNamesByUserId);
        var availableRoles = DistinctNames(roleNamesByUserId);

        return new OnsiteRosterResult(rows, availableCamps, availableTeams, availableRoles);
    }

    private async Task<Dictionary<Guid, HashSet<string>>> BuildCampNamesAsync(
        Guid eventSettingsId, HashSet<Guid> onsiteIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, HashSet<string>>();
        var camping = await _camps.GetVisibleCampingAsync(eventSettingsId, ct);
        foreach (var (userId, camp) in camping)
        {
            if (!onsiteIds.Contains(userId)) continue;
            var name = camp.CampId is null ? _sharedLocalizer["Settings_TabFreeCamping"].Value : camp.CampName;
            if (name is not null) Add(result, userId, name);
        }
        return result;
    }

    private async Task<Dictionary<Guid, HashSet<string>>> BuildTeamNamesAsync(
        HashSet<Guid> onsiteIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, HashSet<string>>();
        var teamsById = await _teams.GetTeamsAsync(ct);
        foreach (var (_, team) in teamsById)
        {
            if (!team.IsActive) continue;
            if (team.IsSystemTeam) continue;
            foreach (var member in team.Members)
            {
                if (!onsiteIds.Contains(member.UserId)) continue;
                Add(result, member.UserId, team.Name);
            }
        }
        return result;
    }

    private async Task<Dictionary<Guid, HashSet<string>>> BuildRoleNamesAsync(
        HashSet<Guid> onsiteIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, HashSet<string>>();
        foreach (var userId in onsiteIds)
        {
            var assignments = await _roles.GetActiveForUserAsync(userId, ct);
            if (assignments.Count == 0) continue;
            foreach (var r in assignments) Add(result, userId, r.RoleName);
        }
        return result;
    }

    private static void Add(Dictionary<Guid, HashSet<string>> map, Guid userId, string name)
    {
        if (!map.TryGetValue(userId, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            map[userId] = set;
        }
        set.Add(name);
    }

    private static IReadOnlyList<string> NamesFor(
        Dictionary<Guid, HashSet<string>> map, Guid userId) =>
        map.TryGetValue(userId, out var set) ? set.ToList() : [];

    private static IReadOnlyList<string> DistinctNames(
        Dictionary<Guid, HashSet<string>> map) =>
        map.Values
            .SelectMany(s => s)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
