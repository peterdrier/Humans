using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Users.Contracts;
using Humans.Cron.Domain;
using Humans.Cron.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Cron.Controllers;

[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Cron")]
internal sealed class CronController(
    IUserService userService,
    ICronService cron,
    CronJobs jobs,
    CronRunner runner,
    ILogger<CronController> logger) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await cron.GetOverviewAsync(ct));

    [HttpGet("{id}")]
    public async Task<IActionResult> Job(string id, CancellationToken ct) =>
        await cron.GetJobRunsAsync(id, ct) is { } runs ? View(runs) : NotFound();

    [HttpPost("{id}/RunNow")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public IActionResult RunNow(string id, string? returnTo)
    {
        if (jobs.FindRunnable(id) is not { } job)
            return NotFound();

        if (runner.TryStart(job, CronRunTrigger.RunNow))
        {
            logger.LogInformation("Admin started cron job {JobId} by hand", id);
            SetSuccess($"Started {id}. Its result shows here when it finishes.");
        }
        else
        {
            SetInfo($"{id} is already running.");
        }

        return string.Equals(returnTo, "job", StringComparison.Ordinal) ? RedirectToAction(nameof(Job), new { id }) : RedirectToAction(nameof(Index));
    }
}
