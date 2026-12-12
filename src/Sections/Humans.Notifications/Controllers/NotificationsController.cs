using Humans.Notifications.Services;
using Humans.Base.Attributes;
using Humans.Base.Controllers;
using Humans.Notifications.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;

namespace Humans.Notifications.Controllers;

[Authorize]
[Route("Notifications")]
[AllowBeforeActiveMembership]
internal sealed class NotificationsController(
    INotificationInboxService inboxService,
    IUserService userService) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? search, string? tab = "unread")
    {
        if (GetCurrentUserId() is null) return Unauthorized();
        return View(await BuildModelAsync(tab, search));
    }

    [HttpGet("Popup")]
    public async Task<IActionResult> GetPopup()
    {
        if (GetCurrentUserId() is null) return Unauthorized();
        return PartialView("_NotificationPopup", await BuildModelAsync("unread", null));
    }

    private async Task<NotificationInboxViewModel> BuildModelAsync(string? tab, string? search)
    {
        var result = await inboxService.GetInboxAsync(HttpContext.RequestAborted);
        var active = tab is "work" or "history" ? tab : "unread";
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        bool Match(string? text) => term is null || text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
        var rows = active is "history" ? result.History : result.Unread;
        return new NotificationInboxViewModel(
            rows.Where(r => Match(r.Title) || Match(r.Body)).OrderByDescending(r => r.Priority)
                .ThenByDescending(r => r.CreatedAt).ToList(),
            result.Meters.Where(m => Match(m.Title) || Match(m.Audience)).OrderByDescending(m => m.Priority).ToList(),
            result.Unread.Count, result.Meters.Sum(m => m.Count), result.Incomplete, active, term);
    }

    [HttpPost("MarkRead/{id:guid}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> MarkRead(Guid id) => MarkSelectionAsync([id]);

    [HttpPost("MarkAllRead")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> MarkAllRead([FromForm] List<Guid> selectedIds) => MarkSelectionAsync(selectedIds);

    private async Task<IActionResult> MarkSelectionAsync(List<Guid> ids)
    {
        if (GetCurrentUserId() is null) return Unauthorized();
        if (!ModelState.IsValid || ids.Count == 0 || ids.Contains(Guid.Empty)) return BadRequest(ModelState);
        if (!await inboxService.MarkReadAsync(ids, HttpContext.RequestAborted)) return NotFound();

        return Request.Headers.XRequestedWith == "XMLHttpRequest" ? Ok() : RedirectToAction(nameof(Index));
    }

    [HttpPost("ClickThrough/{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClickThrough(Guid id)
    {
        if (GetCurrentUserId() is null) return Unauthorized();
        var url = await inboxService.ClickThroughAsync(id, HttpContext.RequestAborted);
        return url is not null && Url.IsLocalUrl(url) ? LocalRedirect(url) : NotFound();
    }
}
