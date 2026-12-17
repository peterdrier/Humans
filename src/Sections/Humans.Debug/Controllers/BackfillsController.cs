using System.Globalization;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Debug.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Debug.Controllers;

/// <summary>The anonymous counts-only twin is <c>/api/backfills</c> (<see cref="Section"/>).</summary>
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Debug/Backfills")]
internal sealed class BackfillsController(
    IUserService userService,
    BackfillService backfills) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index() =>
        View((await backfills.GetReportsAsync())
            .OrderBy(report => report.Backfill.Section, StringComparer.Ordinal)
            .ThenBy(report => report.Backfill.Key, StringComparer.Ordinal)
            .ToList());

    [HttpPost("Apply")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Apply(string key)
    {
        if (GetCurrentUserId() is not { } actorId)
            return Unauthorized();

        var rows = await backfills.ApplyAsync(key, actorId);
        if (rows is null)
            return NotFound();

        SetSuccess(string.Create(CultureInfo.InvariantCulture, $"{key}: {rows} row(s) written."));
        return RedirectToAction(nameof(Index), null, key);
    }
}
