using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.LLMs.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.LLMs.Controllers;

[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("LLMs")]
internal sealed class LLMsController(
    IUserService userService,
    ILLMsCallLogService log) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await log.GetDashboardAsync(ct));

    [HttpPost("DefaultModel")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DefaultModel(string model, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Forbid();
        await log.SetDefaultModelAsync(model, actor.Id, ct);
        SetSuccess("Default model saved.");
        return RedirectToAction(nameof(Index));
    }
}
