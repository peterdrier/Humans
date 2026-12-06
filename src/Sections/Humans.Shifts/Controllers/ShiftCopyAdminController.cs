using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Settings.Contracts;
using Humans.Shifts.Models;
using Humans.Shifts.Services;
using Humans.Shifts.Services.Dtos;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Shifts.Controllers;

[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("Shifts/Admin/Copy")]
internal sealed class ShiftCopyAdminController(
    IUserService userService,
    IShiftManagement shiftMgmt,
    IBurnSettingsService burnSettings,
    ISettingsService settings)
    : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index() => View(await BuildAsync(result: null));

    [HttpPost("")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Copy(Guid sourceEventId)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();
        var result = await shiftMgmt.CopyEventRotasAsync(sourceEventId, actorId);
        return View(nameof(Index), await BuildAsync(result));
    }

    private async Task<ShiftCopyViewModel> BuildAsync(RotaCopyResult? result)
    {
        var active = await burnSettings.GetActiveAsync();
        if (active is null) return new ShiftCopyViewModel(null, [], [], result);

        var sources = (await settings.GetAllEventSettingsAsync())
            .Where(e => e.GateOpeningDate < active.GateOpeningDate)
            .OrderByDescending(e => e.GateOpeningDate)
            .Select(e => new CopySourceOption(e.Id, e.EventName))
            .ToList();

        var teams = new List<TeamPublishedRow>();
        foreach (var (teamId, teamName) in await shiftMgmt.GetDepartmentsWithRotasAsync(active.Id))
        {
            var rotas = await shiftMgmt.GetRotasByDepartmentAsync(teamId, active.Id);
            teams.Add(new TeamPublishedRow(teamName, rotas.Count(r => r.Rota.IsVisibleToVolunteers), rotas.Count));
        }

        return new ShiftCopyViewModel(
            active.EventName, sources, [.. teams.OrderBy(t => t.TeamName, StringComparer.Ordinal)], result);
    }
}
