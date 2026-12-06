using Humans.Shifts.Services.Dtos;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Shifts.Domain;
using Humans.Shifts.Data;
using Humans.Users.Contracts;
using Humans.Roles.Contracts;
using Humans.Tickets.Contracts;
using RolePeriod = Humans.Roles.Contracts.RolePeriod;

namespace Humans.Shifts.Services;

/// <summary>No cache of its own: reads the cached rota rows.</summary>
internal sealed class WorkloadService(
    IShiftRotaRows rotaRows,
    ITeamService teamService,
    IRoleService roleService,
    IUserService userService,
    EventCalendarResolver calendarResolver,
    ITicketService tickets) : IWorkloadService
{
    private static readonly decimal AllDayShiftHours = (decimal)Shift.AllDayWindowHours;

    public async Task<WorkloadReport?> GetForActiveEventAsync(CancellationToken ct = default)
    {
        var calendar = await calendarResolver.GetActiveAsync(ct);
        if (calendar is null) return null;

        // Unfiltered: the workload view is admin-only and needs hidden rotas.
        var entries = await rotaRows.GetEventShiftsAsync(new ShiftEventQuery(calendar.Id), ct);

        var allTeams = await teamService.GetTeamsAsync(ct);
        var teamLookup = entries
            .Select(e => e.Rota.TeamId)
            .Distinct()
            .Where(allTeams.ContainsKey)
            .ToDictionary(id => id, id => allTeams[id]);

        var roles = ActiveRoles(allTeams, await roleService.GetRolesAsync(ct));
        var rolePersonHours = BuildRolePersonHours(roles);
        var roleDeptHours = BuildRoleDeptHours(roles);

        var byRota = BuildByRota(entries, teamLookup);
        var byDepartment = BuildByDepartment(entries, teamLookup, roleDeptHours);
        var byPerson = await BuildByPersonAsync(entries, calendar, rolePersonHours, ct);

        return new WorkloadReport(
            EventYear: calendar.Year,
            ByPerson: byPerson,
            ByRota: byRota,
            ByDepartment: byDepartment);
    }

    public async Task<IdleTicketHolders?> GetIdleTicketHoldersAsync(CancellationToken ct = default)
    {
        var calendar = await calendarResolver.GetActiveAsync(ct);
        if (calendar is null) return null;

        // Unfiltered like the workload report: a signup on a hidden or admin-only rota still counts.
        var entries = await rotaRows.GetEventShiftsAsync(new ShiftEventQuery(calendar.Id), ct);
        var contributing = entries
            .SelectMany(e => e.Signups)
            .Where(s => s.Status is SignupStatus.Confirmed or SignupStatus.Pending)
            .Select(s => s.UserId)
            .ToHashSet();
        var roles = ActiveRoles(await teamService.GetTeamsAsync(ct), await roleService.GetRolesAsync(ct));
        contributing.UnionWith(roles.SelectMany(r => r.HolderIds));

        var holders = (await tickets.GetAllParticipationsAsync(ct))
            .Where(p => p.EventSettingsId == calendar.Id && p.HasTicket)
            .DistinctBy(p => p.UserId)
            .ToList();
        var idle = holders.Where(p => !contributing.Contains(p.UserId)).ToList();
        var users = await userService.GetUserInfosAsync(idle.Select(p => p.UserId), ct);

        var rows = idle
            .Where(p => users.TryGetValue(p.UserId, out var user) && !user.IsGdprAnonymized)
            .Select(p =>
            {
                var user = users[p.UserId];
                var name = !string.IsNullOrWhiteSpace(user.BurnerName) ? user.BurnerName : "(no name)";
                return new IdleTicketHolderRow(p.UserId, name, user.Email, p.OnsiteSince);
            })
            .OrderBy(r => r.DisplayName, StringComparer.Ordinal)
            .ToList();
        return new IdleTicketHolders(calendar.Year, holders.Count, rows);
    }

    private static decimal HoursOf(ShiftInfo shift) =>
        shift.IsAllDay ? AllDayShiftHours : (decimal)shift.DurationHours;

    private static (int PlannedSlots, int FilledSlots, int Pending, decimal PlannedHours, decimal FilledHours)
        SumShiftWorkload(IEnumerable<EventShift> shifts)
    {
        (int PlannedSlots, int FilledSlots, int Pending, decimal PlannedHours, decimal FilledHours) totals = default;
        checked
        {
            foreach (var shift in shifts)
            {
                var hours = HoursOf(shift.Shift);
                var filled = Math.Min(shift.ConfirmedCount, shift.Shift.MaxVolunteers);
                totals.PlannedSlots += shift.Shift.MaxVolunteers;
                totals.FilledSlots += filled;
                totals.Pending += shift.Signups.Count(s => s.Status == SignupStatus.Pending);
                totals.PlannedHours += hours * shift.Shift.MaxVolunteers;
                totals.FilledHours += hours * filled;
            }
        }
        return totals;
    }

    // Unsorted; the controller orders for display.
    private static List<WorkloadByRotaRow> BuildByRota(
        IReadOnlyList<EventShift> entries,
        IReadOnlyDictionary<Guid, TeamInfo> teamLookup) =>
        entries
            .GroupBy(e => e.Rota.Id)
            .Select(g =>
            {
                var rota = g.First().Rota;
                var totals = SumShiftWorkload(g);
                var teamName = teamLookup.TryGetValue(rota.TeamId, out var team) ? team.Name : "(unknown)";
                return new WorkloadByRotaRow(
                    RotaName: rota.Name,
                    TeamName: teamName,
                    ShiftCount: g.Count(),
                    PlannedSlots: totals.PlannedSlots,
                    FilledSlots: totals.FilledSlots,
                    PendingSignupCount: totals.Pending,
                    PlannedHours: totals.PlannedHours,
                    FilledHours: totals.FilledHours);
            })
            .ToList();

    private static List<WorkloadByDepartmentRow> BuildByDepartment(
        IReadOnlyList<EventShift> entries,
        IReadOnlyDictionary<Guid, TeamInfo> teamLookup,
        IReadOnlyDictionary<Guid, RoleDeptHours> roleDeptHours)
    {
        var rows = entries
            .GroupBy(e => e.Rota.TeamId)
            .ToDictionary(g => g.Key, g =>
            {
                var totals = SumShiftWorkload(g);
                var (teamName, teamSlug) = teamLookup.TryGetValue(g.Key, out var team)
                    ? (team.Name, team.Slug)
                    : ("(unknown)", string.Empty);
                var rotaCount = g.Select(e => e.Rota.Id).Distinct().Count();
                return new WorkloadByDepartmentRow(
                    TeamName: teamName,
                    TeamSlug: teamSlug,
                    RotaCount: rotaCount,
                    ShiftCount: g.Count(),
                    PlannedSlots: totals.PlannedSlots,
                    FilledSlots: totals.FilledSlots,
                    PlannedHours: totals.PlannedHours,
                    FilledHours: totals.FilledHours);
            });

        // Teams that own roles but no rotas in this event still get a row.
        foreach (var (teamId, role) in roleDeptHours)
        {
            rows[teamId] = rows.TryGetValue(teamId, out var existing)
                ? existing with
                {
                    PlannedHours = existing.PlannedHours + role.PlannedHours,
                    FilledHours = existing.FilledHours + role.FilledHours,
                }
                : new WorkloadByDepartmentRow(
                    TeamName: role.TeamName,
                    TeamSlug: role.TeamSlug,
                    RotaCount: 0,
                    ShiftCount: 0,
                    PlannedSlots: 0,
                    FilledSlots: 0,
                    PlannedHours: role.PlannedHours,
                    FilledHours: role.FilledHours);
        }

        return rows.Values.ToList();
    }

    private async Task<List<WorkloadByPersonRow>> BuildByPersonAsync(
        IReadOnlyList<EventShift> entries,
        BurnSettingsInfo es,
        IReadOnlyDictionary<Guid, RolePersonHours> rolePersonHours,
        CancellationToken ct)
    {
        // Pending is a count only, so queued work doesn't inflate burnout.
        var perUser = new Dictionary<Guid, (int Confirmed, int Pending, decimal YearRound, decimal Build, decimal Event, decimal Strike)>();
        foreach (var shift in entries)
        {
            var hours = HoursOf(shift.Shift);
            var period = shift.Shift.GetShiftPeriod(es);
            foreach (var signup in shift.Signups)
            {
                if (signup.Status is not (SignupStatus.Confirmed or SignupStatus.Pending))
                    continue;

                perUser.TryGetValue(signup.UserId, out var totals);
                if (signup.Status == SignupStatus.Confirmed)
                {
                    totals = period switch
                    {
                        ShiftPeriod.Build => totals with { Confirmed = totals.Confirmed + 1, Build = totals.Build + hours },
                        ShiftPeriod.Event => totals with { Confirmed = totals.Confirmed + 1, Event = totals.Event + hours },
                        _ => totals with { Confirmed = totals.Confirmed + 1, Strike = totals.Strike + hours },
                    };
                }
                else
                {
                    totals = totals with { Pending = totals.Pending + 1 };
                }
                perUser[signup.UserId] = totals;
            }
        }

        // A role-only holder, with no signups, still gets a row.
        foreach (var (userId, role) in rolePersonHours)
        {
            perUser.TryGetValue(userId, out var totals);
            perUser[userId] = totals with
            {
                YearRound = totals.YearRound + role.YearRound,
                Build = totals.Build + role.Build,
                Event = totals.Event + role.Event,
                Strike = totals.Strike + role.Strike,
            };
        }

        if (perUser.Count == 0) return new List<WorkloadByPersonRow>();

        var users = await userService.GetUserInfosAsync(perUser.Keys, ct);

        return perUser
            .Select(kvp =>
            {
                var name = users.TryGetValue(kvp.Key, out var user)
                    ? (!string.IsNullOrWhiteSpace(user.BurnerName) ? user.BurnerName : "(no name)")
                    : "(unknown user)";
                return new WorkloadByPersonRow(
                    UserId: kvp.Key,
                    DisplayName: name,
                    ConfirmedSignupCount: kvp.Value.Confirmed,
                    PendingSignupCount: kvp.Value.Pending,
                    YearRoundHours: kvp.Value.YearRound,
                    BuildHours: kvp.Value.Build,
                    EventHours: kvp.Value.Event,
                    StrikeHours: kvp.Value.Strike);
            })
            .ToList();
    }

    private sealed record RolePersonHours(decimal YearRound, decimal Build, decimal Event, decimal Strike);

    private sealed record RoleDeptHours(string TeamName, string TeamSlug, decimal PlannedHours, decimal FilledHours);

    private sealed record TeamRoleHours(
        Guid TeamId, string TeamName, string TeamSlug, int SlotCount, int? EstimatedHours, RolePeriod Period,
        IReadOnlyList<Guid> HolderIds);

    // Old Teams roles still to move, plus Roles' team roles. Deactivation doesn't clear old role assignments, so a
    // retired team's stale holders would otherwise leak in.
    private static List<TeamRoleHours> ActiveRoles(
        IReadOnlyDictionary<Guid, TeamInfo> allTeams, IReadOnlyList<RoleInfo> roles)
    {
        var old = allTeams.Values
            .Where(t => t.IsActive)
            .SelectMany(t => t.RoleDefinitions ?? [])
            .Select(r => new TeamRoleHours(r.TeamId, r.TeamName, r.TeamSlug, r.SlotCount, r.EstimatedHours,
                (RolePeriod)(int)r.Period,
                r.Assignments.Select(a => a.AssignedUserId).OfType<Guid>().ToList()));
        var moved = roles
            .Where(r => string.Equals(r.Owner.Kind, TeamOwner.Kind, StringComparison.Ordinal)
                        && allTeams.TryGetValue(r.Owner.Id, out var team) && team.IsActive)
            .Select(r => new TeamRoleHours(r.Owner.Id, allTeams[r.Owner.Id].Name, allTeams[r.Owner.Id].Slug,
                r.SlotCount, r.EstimatedHours, r.Period, r.Holders.Select(h => h.UserId).ToList()));
        return [.. old, .. moved];
    }

    // Each holder gets the role's full annual estimate.
    private static Dictionary<Guid, RolePersonHours> BuildRolePersonHours(IEnumerable<TeamRoleHours> roles)
    {
        var perUser = new Dictionary<Guid, RolePersonHours>();
        foreach (var role in roles)
        {
            if (role.EstimatedHours is not { } est) continue;
            foreach (var userId in role.HolderIds)
            {
                perUser.TryGetValue(userId, out var h);
                h ??= new RolePersonHours(0, 0, 0, 0);
                perUser[userId] = role.Period switch
                {
                    RolePeriod.Build => h with { Build = h.Build + est },
                    RolePeriod.Event => h with { Event = h.Event + est },
                    RolePeriod.Strike => h with { Strike = h.Strike + est },
                    _ => h with { YearRound = h.YearRound + est },
                };
            }
        }
        return perUser;
    }

    private static Dictionary<Guid, RoleDeptHours> BuildRoleDeptHours(IEnumerable<TeamRoleHours> roles)
    {
        var perTeam = new Dictionary<Guid, RoleDeptHours>();
        foreach (var role in roles)
        {
            if (role.EstimatedHours is not { } est) continue;
            perTeam.TryGetValue(role.TeamId, out var h);
            h ??= new RoleDeptHours(role.TeamName, role.TeamSlug, 0, 0);
            perTeam[role.TeamId] = h with
            {
                PlannedHours = h.PlannedHours + (decimal)est * role.SlotCount,
                FilledHours = h.FilledHours + (decimal)est * role.HolderIds.Count,
            };
        }
        return perTeam;
    }
}
