using System.ComponentModel;
using System.Text.Json.Serialization;
using Humans.Audit.Contracts;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Shifts.Authorization;
using Humans.Shifts.Contracts;
using Humans.Shifts.Domain;
using Humans.Shifts.Helpers;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Dtos;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NodaTime;
using NodaTime.Text;

namespace Humans.Shifts.Mcp;

internal enum ShiftManageAction
{
    [JsonStringEnumMemberName("add_rota")] AddRota,
    [JsonStringEnumMemberName("edit_rota")] EditRota,
    [JsonStringEnumMemberName("add_shift")] AddShift,
    [JsonStringEnumMemberName("edit_shift")] EditShift,
    [JsonStringEnumMemberName("preview")] Preview,
    [JsonStringEnumMemberName("generate")] Generate
}

[McpServerToolType]
[Authorize(Policy = ShiftsManagerPolicy.Name)]
internal sealed class ShiftManagerTool(
    IShiftManagement shifts, IBurnSettingsService settings, ITeamService teams, IPermissionService permissions,
    IAuditLogService audit, IClock clock)
{
    [McpServerTool(Name = "shift_manage", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("New rotas hidden. Preview/generate daily through end.")]
    public async Task<object> ManageAsync(
        RequestContext<CallToolRequestParams> context,
        ShiftManageAction action,
        string team,
        Guid? rota = null,
        Guid? shift = null,
        string? name = null,
        string? description = null,
        string? info = null,
        ShiftPriority? priority = null,
        RotaPeriod? period = null,
        SignupPolicy? policy = null,
        string[]? tags = null,
        bool? hidden = null,
        string? date = null,
        string? end = null,
        string? start = null,
        double? hours = null,
        int? min = null,
        int? max = null,
        bool? adminOnly = null,
        CancellationToken ct = default)
    {
        var actor = context.User?.GetUserId() ?? throw new McpException("Sign in required.");
        var department = await ShiftsTool.ResolveTeamAsync(teams, team, ct);
        if (!await permissions.HasAsync(actor, ShiftsPermissions.Manage, TeamOwner.Of(department.Id), ct))
            throw new McpException("Cannot manage shifts for this team.");
        var burn = await settings.GetActiveAsync(ct) ?? throw new McpException("No active event.");
        if (!Enum.IsDefined(action) || priority.HasValue && !Enum.IsDefined(priority.Value)
            || period.HasValue && !Enum.IsDefined(period.Value) || policy.HasValue && !Enum.IsDefined(policy.Value))
            throw new McpException("Unknown action, priority, period or policy.");
        if (description?.Length > 2000 || info?.Length > 2000)
            throw new McpException("Description and info each allow 2000 characters.");

        ShiftAdminRota? plan = null;
        if (action == ShiftManageAction.AddRota)
        {
            if (rota != null) throw new McpException("Omit rota when creating one.");
        }
        else
        {
            if (rota == null) throw new McpException("Supply the rota id.");
            plan = (await shifts.GetRotasByDepartmentAsync(department.Id, burn.Id, ct))
                .FirstOrDefault(r => r.Rota.Id == rota) ?? throw new McpException("Rota not found for this team and event.");
        }

        var hasRotaFields = name != null || info != null || priority != null || period != null || policy != null
            || tags != null || hidden != null;
        var hasShiftFields = date != null || start != null || hours != null || min != null || max != null || adminOnly != null;
        if (action is ShiftManageAction.AddRota or ShiftManageAction.EditRota)
        {
            if (shift != null || hasShiftFields || end != null || !hasRotaFields && description == null)
                throw new McpException("Supply only rota fields.");
            var current = plan?.Rota;
            name = name?.Trim() ?? current?.Name;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
                throw new McpException("Supply a rota name up to 256 characters.");
            var tagIds = tags == null ? null : await TagIdsAsync(tags, ct);
            var input = new UpdateRotaInput(current?.Id ?? Guid.NewGuid(), name, description ?? current?.Description,
                info ?? current?.PracticalInfo, priority ?? current?.Priority ?? ShiftPriority.Normal,
                policy ?? current?.Policy ?? SignupPolicy.Public, period ?? current?.Period ?? RotaPeriod.Event,
                !hidden ?? current?.IsVisibleToVolunteers ?? false, tagIds);
            if (current == null)
            {
                await shifts.CreateRotaAsync(new Rota
                {
                    Id = input.RotaId,
                    EventSettingsId = burn.Id,
                    TeamId = department.Id,
                    Name = name,
                    Description = input.Description,
                    PracticalInfo = input.PracticalInfo,
                    Priority = input.Priority,
                    Policy = input.Policy,
                    Period = input.Period,
                    IsVisibleToVolunteers = input.IsVisibleToVolunteers,
                    CreatedAt = clock.GetCurrentInstant()
                }, tagIds);
            }
            else if (!await shifts.UpdateRotaAsync(input))
                throw new McpException("Rota not found.");

            await audit.LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Rota), input.RotaId,
                $"MCP {action} for team {department.Id}, visible {input.IsVisibleToVolunteers}.", actor);
            return new { Rota = input.RotaId, input.Name, Hidden = !input.IsVisibleToVolunteers };
        }

        if (hasRotaFields || plan == null) throw new McpException("Rota fields require a rota action.");
        if (action == ShiftManageAction.EditShift ? shift == null : shift != null)
            throw new McpException("Only edit_shift takes a shift id and requires it.");
        var previous = shift == null ? null : plan.Shifts.FirstOrDefault(s => s.Shift.Id == shift)
            ?? throw new McpException("Shift not found on this rota.");
        var slot = previous?.Shift;
        var day = date == null ? slot?.DayOffset ?? throw new McpException("Supply date.") : Offset(date, burn);
        var minimum = min ?? slot?.MinVolunteers ?? throw new McpException("Supply min.");
        var maximum = max ?? slot?.MaxVolunteers ?? throw new McpException("Supply max.");
        var allDay = slot?.IsAllDay ?? plan.Rota.Period != RotaPeriod.Event;
        if (allDay && (start != null || hours != null))
            throw new McpException("All-day shifts have no start or hours.");
        var time = slot?.StartTime ?? LocalTime.Midnight;
        if (start != null && !start.TryParseInvariantLocalTime(out time) || !allDay && start == null && slot == null)
            throw new McpException("Supply start as HH:mm in event time.");
        var duration = hours ?? slot?.DurationHours ?? (allDay ? 24 : throw new McpException("Supply hours."));

        if (action is ShiftManageAction.Preview or ShiftManageAction.Generate)
        {
            if (description != null || adminOnly != null)
                throw new McpException("Generation takes dates, staffing and Event times only.");
            var last = end == null ? day : Offset(end, burn);
            if (last < day) throw new McpException("End precedes date.");
            var preview = action == ShiftManageAction.Preview;
            if (!allDay && plan.Shifts.Any(s => s.Shift.DayOffset >= day && s.Shift.DayOffset <= last && s.Shift.StartTime == time))
                throw new McpException("A shift already starts at that time in this range.");
            var result = allDay
                ? await shifts.CreateBuildStrikeShiftsAsync(new(plan.Rota.Id, department.Id,
                    Enumerable.Range(day, last - day + 1).Select(d => new DayStaffingInput(d, minimum, maximum)).ToArray(), preview))
                : await shifts.GenerateEventShiftsAsync(new(plan.Rota.Id, department.Id, day, last,
                    [new ShiftTimeSlotInput(time, duration)], minimum, maximum, preview));
            if (!result.Succeeded) throw new McpException(result.Message);
            if (!preview)
                await audit.LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Rota), plan.Rota.Id,
                    $"MCP generated shifts for team {department.Id}, days {day} to {last}, staffing {minimum}-{maximum}.", actor);
            return new { Rota = plan.Rota.Id, result.Message };
        }

        if (end != null || !hasShiftFields && description == null)
            throw new McpException("Supply individual shift fields without end.");
        if (previous != null && maximum < previous.ConfirmedCount)
            throw new McpException("Maximum is below confirmed attendance.");
        var change = slot == null
            ? await shifts.CreateShiftAsync(new(plan.Rota.Id, department.Id, description, day, time, duration,
                minimum, maximum, adminOnly ?? false, allDay))
            : await shifts.UpdateShiftAsync(new(slot.Id, department.Id, description ?? slot.Description,
                day, time, duration, minimum, maximum, adminOnly ?? slot.AdminOnly));
        if (!change.Succeeded || !change.ShiftId.HasValue) throw new McpException(change.Message);
        await audit.LogAsync(ShiftsAuditActions.ShiftPlanChanged, nameof(Shift), change.ShiftId.Value,
            $"MCP {action} on rota {plan.Rota.Id}, day {day}, staffing {minimum}-{maximum}.", actor);
        return new { Rota = plan.Rota.Id, Shift = change.ShiftId.Value, change.Message };
    }

    private async Task<Guid[]> TagIdsAsync(string[] tags, CancellationToken ct)
    {
        var known = await shifts.GetTagsAsync(ct: ct);
        return tags.Select(tag => known.FirstOrDefault(t => string.Equals(t.Name, tag, StringComparison.OrdinalIgnoreCase))?.Id
            ?? throw new McpException("Unknown tag. Read shifts for this team to list tags.")).Distinct().ToArray();
    }

    private static int Offset(string text, BurnSettingsInfo burn)
    {
        var date = LocalDatePattern.Iso.Parse(text);
        if (!date.Success) throw new McpException("Use YYYY-MM-DD.");
        var day = Period.Between(burn.GateOpeningDate, date.Value, PeriodUnits.Days).Days;
        if (day < burn.BuildStartOffset || day > burn.StrikeEndOffset)
            throw new McpException("Date is outside the active event calendar.");
        return day;
    }
}
