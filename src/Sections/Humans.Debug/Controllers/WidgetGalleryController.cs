using System.Collections.Concurrent;
using Humans.Tickets.Contracts;
using Humans.Base.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using Humans.Base.Authorization;
using Humans.Base.Models;
using Humans.Users.Contracts;

namespace Humans.Debug.Controllers;

/// <summary>
/// Board/Admin catalog of every reusable UI widget — TagHelpers, ViewComponents, and
/// shared partials — rendered against hard-coded sample data so designers and developers
/// can see what exists, what it's called, and how it looks filled in. Companion to
/// <c>/ColorPalette</c>. Admin dev tool — linked from the admin sidebar "Design" group.
/// This controller resolves sample data for Base and Shell widgets only; each section's
/// own widgets arrive through the <c>ChromeSlots.WidgetGallery</c> chrome slot.
/// </summary>
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Debug/WidgetGallery")]
internal sealed class WidgetGalleryController(IUserService userService) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        if (await GetCurrentUserInfoAsync() is not { } currentUser)
            return NotFound();

        var displayName = string.IsNullOrEmpty(currentUser.BurnerName)
            ? "Current user"
            : currentUser.BurnerName;

        var model = new WidgetGalleryViewModel
        {
            CurrentUserId = currentUser.Id,
            CurrentUserDisplayName = displayName,
            SamplePager = new PagerViewModel(totalPages: 8, currentPage: 3, action: "Index"),
            SampleTableRows = SampleRows(),
        };

        return View(model);
    }

    /// <summary>The act-in-place table demo's row action: toggles a sample row's approval.</summary>
    [HttpPost("TableDemo/Approve")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public IActionResult ApproveTableDemoRow(string name)
    {
        if (!SampleRows().Exists(r => string.Equals(r.Name, name, StringComparison.Ordinal)))
        {
            SetError($"No demo row called {name}.");
            return RedirectToAction(nameof(Index));
        }

        var approved = DemoApprovals.AddOrUpdate(name, true, (_, was) => !was);
        SetSuccess(approved ? $"Approved {name}." : $"Withdrew approval for {name}.");
        return RedirectToAction(nameof(Index));
    }

    // Shared by every viewer and reset on restart: it only exists to demo TableModel.ActInPlace().
    private static readonly ConcurrentDictionary<string, bool> DemoApprovals = new(StringComparer.Ordinal);

    private static List<TableDemoRow> SampleRows()
    {
        List<TableDemoRow> rows =
        [
            new()
            {
                Name = "Sparkle", Amount = 120.50m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(400)), Status = TicketAttendeeStatus.Valid, IsVip = true
            },
            new()
            {
                Name = "Embers", Amount = 95.00m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(120)), Status = TicketAttendeeStatus.CheckedIn, IsVip = false
            },
            new() { Name = "Dusty", Amount = 240.00m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(30)), Status = TicketAttendeeStatus.Void, IsVip = false },
            new() { Name = "Nova", Amount = 95.00m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(10)), Status = TicketAttendeeStatus.Valid, IsVip = false },
        ];
        rows.ForEach(r => r.IsApproved = DemoApprovals.TryGetValue(r.Name, out var approved) && approved);
        return rows;
    }
}

internal sealed class WidgetGalleryViewModel
{
    public required Guid CurrentUserId { get; init; }
    public required string CurrentUserDisplayName { get; init; }
    public required PagerViewModel SamplePager { get; init; }
    public List<TableDemoRow> SampleTableRows { get; set; } = [];
}

internal sealed class TableDemoRow
{
    public string Name { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public Instant JoinedAt { get; set; }
    public TicketAttendeeStatus Status { get; set; }
    public bool IsVip { get; set; }
    public bool IsApproved { get; set; }
}
