using System.ComponentModel;
using Humans.Base.Enums;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Shifts.Authorization;
using Humans.Shifts.Contracts;
using Humans.Shifts.Services;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime.Text;

namespace Humans.Shifts.Mcp;

[McpServerToolType]
[Authorize]
internal sealed class ShiftsTool(
    IShiftManagement shifts, IBurnSettingsService settings, ITeamService teams,
    IPermissionService permissions, ShiftsCaller caller)
{
    [McpServerTool(Name = "shifts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Active event rotas and coverage. Give rota or shift for details. Include team to see its planning view.")]
    public async Task<object> ReadAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Slug or id.")] string? team = null,
        Guid? rota = null,
        Guid? shift = null,
        [Description("List teams whose shifts you manage.")] bool managed = false,
        CancellationToken ct = default)
    {
        if (context.User?.GetUserId() is null) throw new McpException("Sign in required.");
        if (managed)
        {
            if (team != null || rota != null || shift != null)
                throw new McpException("Use managed alone to list teams.");
            return (await ShiftsManagerPolicy.ManagedTeamsAsync(teams, permissions, ct))
                .Select(t => new { t.Id, t.Name, t.Slug }).ToArray();
        }

        var burn = await settings.GetActiveAsync(ct) ?? throw new McpException("No active event.");
        var department = team == null ? null : await ResolveTeamAsync(teams, team, ct);
        var access = department == null ? default : await caller.GetPlanningAccessAsync(department.Id, ct);
        var canManage = access.CanManage;
        var planning = access.CanRead;
        IEnumerable<Plan> plans;
        if (planning)
        {
            var rows = await shifts.GetRotasByDepartmentAsync(department!.Id, burn.Id, ct);
            plans = rows.Select(r => new Plan(r.Rota, department.Name,
                r.Shifts.Select(s => new Slot(s.Shift, s.ConfirmedCount)).ToArray()));
        }
        else
        {
            var browse = await caller.GetBrowseAccessAsync(ct);
            if (browse.Status == ShiftBrowseStatus.SignInRequired) throw new McpException("Sign in required.");
            if (browse.Status == ShiftBrowseStatus.NameRequired) throw new McpException("Complete your name before browsing shifts.");
            if (browse.Status == ShiftBrowseStatus.NoActiveEvent) throw new McpException("No active event.");
            if (browse.Status == ShiftBrowseStatus.Closed) throw new McpException("Shift browsing is closed.");
            var rows = await shifts.GetBrowseShiftsAsync(new ShiftBrowseQuery(burn.Id, department?.Id, Flags: browse.Flags), ct);
            plans = rows.GroupBy(r => r.Rota.Id).Select(g => new Plan(g.First().Rota, g.First().DepartmentName,
                g.Select(s => new Slot(s.Shift, s.ConfirmedCount)).ToArray()));
        }

        string Date(int day) => LocalDatePattern.Iso.Format(burn.GateOpeningDate.PlusDays(day));
        if (rota == null && shift == null)
            return new
            {
                burn.EventName,
                burn.TimeZoneId,
                Build = Date(burn.BuildStartOffset),
                Gate = Date(0),
                EventEnd = Date(burn.EventEndOffset),
                StrikeEnd = Date(burn.StrikeEndOffset),
                CanManage = department == null ? (bool?)null : canManage,
                Tags = canManage ? (await shifts.GetTagsAsync(ct: ct)).Select(t => t.Name).ToArray() : null,
                Rotas = plans.Select(p => new
                {
                    p.Rota.Id,
                    p.Team,
                    p.Rota.TeamId,
                    p.Rota.Name,
                    Period = p.Rota.Period.ToString(),
                    Priority = p.Rota.Priority.ToString(),
                    Hidden = !p.Rota.IsVisibleToVolunteers,
                    Shifts = p.Slots.Length,
                    Confirmed = p.Slots.Sum(s => s.Confirmed),
                    Needed = p.Slots.Sum(s => Math.Max(0, s.Shift.MinVolunteers - s.Confirmed))
                }).ToArray()
            };

        var plan = plans.FirstOrDefault(p => (rota == null || p.Rota.Id == rota)
            && (shift == null || p.Slots.Any(s => s.Shift.Id == shift))) ?? throw new McpException("Rota or shift not found.");
        var header = plan.Rota;
        return new
        {
            burn.EventName,
            burn.TimeZoneId,
            plan.Team,
            header.TeamId,
            Rota = header.Id,
            header.Name,
            header.Description,
            Info = planning ? header.PracticalInfo : null,
            Priority = header.Priority.ToString(),
            Period = header.Period.ToString(),
            Policy = header.Policy.ToString(),
            Hidden = !header.IsVisibleToVolunteers,
            Tags = header.Tags.Select(t => t.Name).ToArray(),
            Shifts = plan.Slots.Where(s => shift == null || s.Shift.Id == shift)
                .OrderBy(s => s.Shift.DayOffset).ThenBy(s => s.Shift.StartTime)
                .Select(s => new
                {
                    s.Shift.Id,
                    Date = Date(s.Shift.DayOffset),
                    Start = s.Shift.IsAllDay ? "all day" : s.Shift.StartTime.ToInvariantTime(),
                    Hours = s.Shift.IsAllDay ? (double?)null : s.Shift.DurationHours,
                    Min = s.Shift.MinVolunteers,
                    Max = s.Shift.MaxVolunteers,
                    s.Confirmed,
                    s.Shift.AdminOnly,
                    s.Shift.Description
                }).ToArray()
        };
    }

    internal static async Task<TeamInfo> ResolveTeamAsync(ITeamService teams, string team, CancellationToken ct)
    {
        var found = Guid.TryParse(team, out var id)
            ? await teams.GetTeamAsync(id, ct)
            : await teams.GetTeamBySlugAsync(team, ct);
        return found is { SystemTeamType: SystemTeamType.None } ? found : throw new McpException("Team not found.");
    }

    private sealed record Plan(RotaInfo Rota, string Team, Slot[] Slots);
    private sealed record Slot(ShiftInfo Shift, int Confirmed);
}
