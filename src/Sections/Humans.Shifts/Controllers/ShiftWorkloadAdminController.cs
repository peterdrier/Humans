using Humans.Shifts.Contracts;
using Humans.Shifts.Services;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;

namespace Humans.Shifts.Controllers;

[Authorize(Policy = ShiftsPolicies.Read)]
[Route("Shifts/Admin/Workload")]
internal sealed class ShiftWorkloadAdminController(IUserService userService, IWorkloadService workloadService)
    : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var report = await workloadService.GetForActiveEventAsync();
        if (report is null)
            return View(report);

        return View(report with
        {
            ByPerson = report.ByPerson
                .OrderByDescending(r => r.TotalHours)
                .ThenBy(r => r.DisplayName, StringComparer.Ordinal)
                .ToList(),
            ByRota = report.ByRota
                .OrderBy(r => r.TeamName, StringComparer.Ordinal)
                .ThenBy(r => r.RotaName, StringComparer.Ordinal)
                .ToList(),
            ByDepartment = report.ByDepartment
                .OrderBy(r => r.TeamName, StringComparer.Ordinal)
                .ToList(),
        });
    }

    /// <summary>Volunteer coordinators chase ticket holders who have not stepped up yet; Board reads workload but not this list.</summary>
    [HttpGet("NotVolunteering")]
    [Authorize(Policy = ShiftsPolicies.Manage)]
    public async Task<IActionResult> NotVolunteering() =>
        View(await workloadService.GetIdleTicketHoldersAsync());
}
