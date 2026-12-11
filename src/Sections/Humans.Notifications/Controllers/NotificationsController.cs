using Humans.Notifications.Data;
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
    IUserService userService,
    NotificationMeterProvider meterProvider,
    ILogger<NotificationsController> logger) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(
        string? search, string? filter = "all", string? tab = "unread")
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        var result = await inboxService.GetInboxAsync(userId, search, filter, tab);

        var meters = await meterProvider.GetMetersForUserAsync(User, resolvedUserId: userId);

        return View(new NotificationInboxViewModel
        {
            NeedsAttention = result.NeedsAttention
                .OrderByDescending(r => r.CreatedAt).ToList(),
            Informational = result.Informational
                .OrderByDescending(r => r.CreatedAt).ToList(),
            Resolved = result.Resolved
                .OrderByDescending(r => r.CreatedAt).ToList(),
            Meters = meters.OrderByDescending(m => m.Priority).ToList(),
            UnreadCount = result.UnreadCount,
            SearchTerm = search,
            ActiveFilter = filter ?? "all",
            ActiveTab = result.EffectiveTab,
        });
    }

    [HttpGet("Popup")]
    public async Task<IActionResult> GetPopup()
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        var result = await inboxService.GetPopupAsync(userId);

        var meters = await meterProvider.GetMetersForUserAsync(User, resolvedUserId: userId);

        return PartialView("_NotificationPopup", new NotificationPopupViewModel
        {
            Actionable = result.Actionable
                .OrderByDescending(r => r.CreatedAt).ToList(),
            Informational = result.Informational
                .OrderByDescending(r => r.CreatedAt).ToList(),
            Meters = meters.OrderByDescending(m => m.Priority).ToList(),
        });
    }

    [HttpPost("Resolve/{id}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Resolve(Guid id) =>
        DecideAsync(id, (n, userId) => inboxService.ResolveAsync(n, userId));

    [HttpPost("Dismiss/{id}")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Dismiss(Guid id) =>
        DecideAsync(id, (n, userId) => inboxService.DismissAsync(n, userId));

    private async Task<IActionResult> DecideAsync(
        Guid id, Func<Guid, Guid, Task<NotificationMutationOutcome>> decide)
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        var result = await decide(id, userId);
        if (result.NotFound) return NotFound();
        if (result.Forbidden) return Forbid();
        return MutationResponse();
    }

    [HttpPost("MarkRead/{id}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(Guid id)
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        var result = await inboxService.MarkReadAsync(id, userId);

        if (result.NotFound) return NotFound();

        return MutationResponse();
    }

    [HttpPost("MarkAllRead")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead()
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        await inboxService.MarkAllReadAsync(userId);

        return MutationResponse();
    }

    [HttpPost("BulkResolve")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> BulkResolve(List<Guid> selectedIds) =>
        MutateSelectionAsync(selectedIds, "bulk-resolve", (ids, userId) => inboxService.BulkResolveAsync(ids, userId));

    [HttpPost("BulkDismiss")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> BulkDismiss(List<Guid> selectedIds) =>
        MutateSelectionAsync(selectedIds, "bulk-dismiss", (ids, userId) => inboxService.BulkDismissAsync(ids, userId));

    private async Task<IActionResult> MutateSelectionAsync(
        List<Guid> selectedIds, string operation, Func<List<Guid>, Guid, Task> mutate)
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed notification {Operation} selection for user {UserId}", operation, userId);
            return BadRequest(ModelState);
        }

        if (selectedIds.Count == 0)
            return RedirectToAction(nameof(Index));

        await mutate(selectedIds, userId);
        return MutationResponse();
    }

    private IActionResult MutationResponse() =>
        Request.Headers.XRequestedWith == "XMLHttpRequest" ? Ok() : RedirectToAction(nameof(Index));

    [HttpGet("ClickThrough/{id}")]
    public async Task<IActionResult> ClickThrough(Guid id)
    {
        if (GetCurrentUserId() is not { } userId) return Unauthorized();

        var url = await inboxService.ClickThroughAsync(id, userId);

        if (url is null) return NotFound();

        if (Url.IsLocalUrl(url))
            return LocalRedirect(url);

        return RedirectToAction(nameof(Index));
    }
}
