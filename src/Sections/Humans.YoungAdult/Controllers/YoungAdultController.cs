using System.Globalization;
using Humans.Base.Controllers;
using Humans.YoungAdult.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.YoungAdult.Controllers;

/// <summary>Sends a member to Didit from the buy page's banner, and shows the answer when Didit sends them back.</summary>
[Authorize]
[Route("YoungAdult")]
internal sealed class YoungAdultController(YoungAdultService youngAdult, IUserService users) : HumansControllerBase(users)
{
    /// <summary>Tickets' buy page, where the banner lives and where a result leads back to.</summary>
    internal const string BuyPage = "/Tickets/Buy";

    [HttpPost("Start")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start()
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();
        var returnUrl = new Uri(Url.Action(nameof(Result), null, null, Request.Scheme, Request.Host.Value)!);
        var didit = await youngAdult.StartAsync(userId, returnUrl, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        return didit is null ? LocalRedirect(BuyPage) : Redirect(didit.ToString());
    }

    /// <summary>Didit's return. Only the session id is read from the query; its status there is not trusted.</summary>
    [HttpGet("Result")]
    public async Task<IActionResult> Result(string? verificationSessionId)
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();
        var outcome = string.IsNullOrWhiteSpace(verificationSessionId)
            ? YoungAdultOutcome.CheckFailed
            : await youngAdult.CompleteAsync(userId, verificationSessionId);
        return View(outcome);
    }
}
