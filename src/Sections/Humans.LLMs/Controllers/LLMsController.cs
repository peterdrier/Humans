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
    public async Task<IActionResult> Index() => View(await log.GetDashboardAsync());

    [HttpPost("DefaultModel")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DefaultModel(string choice)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();
        var parts = choice.Split('|');
        if (parts.Length == 2 && await log.SetDefaultAsync(parts[0], parts[1], actorId))
            SetSuccess("Default model saved.");
        else
            SetError("That family and effort are not in the catalog.");
        return RedirectToAction(nameof(Index));
    }
}
