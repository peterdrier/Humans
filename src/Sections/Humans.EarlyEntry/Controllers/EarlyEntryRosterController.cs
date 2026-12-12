using Humans.EarlyEntry.Contracts;
using Humans.EarlyEntry.Models;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.EarlyEntry.Controllers;

[Route("Shifts/Admin/EarlyEntry")]
[Authorize(Policy = EarlyEntryPolicies.Roster)]
internal sealed class EarlyEntryRosterController(
    IEarlyEntryService earlyEntryService,
    EarlyEntryRosterXlsxBuilder xlsxBuilder,
    IUserService userService) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(LocalDate? from, LocalDate? to)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        return View(await BuildPageAsync(from, to));
    }

    [Authorize(Policy = EarlyEntryPolicies.Manage)]
    [HttpGet("Xlsx")]
    public async Task<IActionResult> Xlsx(LocalDate? from, LocalDate? to)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        if (await GetCurrentUserInfoAsync() is null)
            return Unauthorized();

        var export = await xlsxBuilder.BuildAsync(await BuildPageAsync(from, to));
        return File(export.Content, export.ContentType, export.FileName);
    }

    private async Task<EarlyEntryRosterPageVm> BuildPageAsync(LocalDate? from, LocalDate? to)
    {
        var rows = await earlyEntryService.GetRosterAsync();
        bool InRange(LocalDate d) => (from is null || d >= from) && (to is null || d <= to);

        // On-site counts run over the whole roster before the range is applied: earlier arrivals are still there.
        var days = EarlyEntryArrivals.ByDay(rows.Select(r => r.EarliestEntryDate))
            .Where(d => InRange(d.Date))
            .ToList();

        // Burner name renders from UserId via <vc:human>; only the page's legal name is read here.
        var vms = new List<EarlyEntryRosterRowVm>();
        foreach (var r in rows.Where(r => InRange(r.EarliestEntryDate)).OrderBy(r => r.EarliestEntryDate).ThenBy(r => r.UserId))
        {
            var info = await FindUserInfoByIdAsync(r.UserId);
            vms.Add(new EarlyEntryRosterRowVm(r.UserId, info?.FullName ?? string.Empty,
                r.EarliestEntryDate, r.Sources, r.HasMultiple));
        }

        return new EarlyEntryRosterPageVm(from, to, days, vms);
    }
}
