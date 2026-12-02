using System.Globalization;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Debug.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Debug.Controllers;

/// <summary>The anonymous counts-only twin is <c>/api/data-migrations</c> (<see cref="Section"/>).</summary>
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Debug/DataMigrations")]
internal sealed class DataMigrationsController(
    IUserService userService,
    DataMigrationService dataMigrations) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View((await dataMigrations.GetReportsAsync(ct))
            .OrderBy(report => report.Migration.Section, StringComparer.Ordinal)
            .ThenBy(report => report.Migration.Key, StringComparer.Ordinal)
            .ToList());

    [HttpPost("Apply")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Apply(string key, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null)
            return Unauthorized();

        var rows = await dataMigrations.ApplyAsync(key, actor.Id, ct);
        if (rows is null)
            return NotFound();

        SetSuccess(string.Create(CultureInfo.InvariantCulture, $"{key}: {rows} row(s) written."));
        return RedirectToAction(nameof(Index), null, key);
    }
}
