using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Users.Contracts;
using Humans.Cron.Models;
using Humans.Cron.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Cron.Controllers;

[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Cron")]
internal sealed class CronController(
    IUserService userService,
    ICronService cron) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] CronTab tab, CancellationToken ct) =>
        View(await cron.GetOverviewAsync(ct) with { Tab = tab });

    [HttpGet("{id}")]
    public async Task<IActionResult> Job(string id, CancellationToken ct) =>
        await cron.GetJobRunsAsync(id, ct) is { } runs ? View(runs) : NotFound();

    [HttpPost("{id}/RunNow")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunNow(string id, string? returnTo, CancellationToken ct)
    {
        if (GetCurrentUserId() is not { } userId)
            return Challenge();

        switch (await cron.RunNowAsync(id, userId, ct))
        {
            case RunNowResult.NotFound:
                return NotFound();
            case RunNowResult.Started:
                SetSuccess($"Started {id}. Its result shows here when it finishes.");
                break;
            default:
                SetInfo($"{id} is already running.");
                break;
        }

        return string.Equals(returnTo, "job", StringComparison.Ordinal)
            ? RedirectToAction(nameof(Job), new { id })
            : RedirectToAction(nameof(Index));
    }
}
