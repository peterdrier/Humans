using Humans.Base;
using Humans.Base.Attributes;
using Humans.Base.Extensions;
using Humans.Base.Interfaces;
using Humans.Base.Models;
using Humans.Development.Models;
using Humans.Development.Services;
using Humans.Tickets.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Development.Controllers;

[Authorize]
[AllowBeforeActiveMembership]
[Route("Development")]
internal sealed class DevelopmentController : Controller
{
    private const string DemoApprovals = "Development.DemoApprovals";

    [HttpGet("")]
    public IActionResult Index() => View();

    [HttpGet("Components")]
    public IActionResult Components()
    {
        if (User.GetUserId() is not { } userId)
            return Challenge();

        return View(new WidgetGalleryViewModel
        {
            CurrentUserId = userId,
            SamplePager = new PagerViewModel(totalPages: 8, currentPage: 3, action: nameof(Components)),
            SampleTableRows = SampleRows(TempData[DemoApprovals] as string),
        });
    }

    // Carry only known sample names through the redirect. Each tab posts its own copy.
    [HttpPost("Components/TableDemo/Approve")]
    [ValidateAntiForgeryToken]
    public IActionResult ApproveTableDemoRow(string name, string? approved)
    {
        var rows = SampleRows(approved);
        var row = rows.Find(r => string.Equals(r.Name, name, StringComparison.Ordinal));
        if (row is null)
            return BadRequest();

        row.IsApproved = !row.IsApproved;
        TempData[DemoApprovals] = string.Join(',', rows.Where(r => r.IsApproved).Select(r => r.Name));
        return RedirectToAction(nameof(Components));
    }

    [HttpGet("ScreenRules/{section?}")]
    public IActionResult ScreenRules(string? section)
    {
        var sections = ScreenRulesFile.Sections;
        var current = section is null
            ? sections[0]
            : sections.FirstOrDefault(s => string.Equals(s.Slug, section, StringComparison.Ordinal));
        if (current is null)
            return NotFound();

        return View(new ScreenRulesPageViewModel { Sections = sections, Current = current });
    }

    [HttpGet("DateFormats")]
    public IActionResult DateFormats() => View(FormatGalleryModelBuilder.Build());

    [HttpGet("Translations")]
    public IActionResult Translations(
        [FromServices] ISectionCatalog sectionCatalog,
        [FromServices] IStringLocalizer<SharedResource> shared,
        [FromServices] IStringLocalizerFactory localizerFactory,
        string? set = null,
        string? q = null,
        bool missing = false) =>
        View(TranslationsPageModelBuilder.Build(shared, localizerFactory, sectionCatalog, set, q, missing));

    private static List<TableDemoRow> SampleRows(string? approved)
    {
        List<TableDemoRow> rows =
        [
            new() { Name = "Sparkle", Amount = 120.50m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(400)), Status = TicketAttendeeStatus.Valid, IsVip = true },
            new() { Name = "Embers", Amount = 95.00m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(120)), Status = TicketAttendeeStatus.CheckedIn, IsVip = false },
            new() { Name = "Dusty", Amount = 240.00m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(30)), Status = TicketAttendeeStatus.Void, IsVip = false },
            new() { Name = "Nova", Amount = 95.00m, JoinedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(10)), Status = TicketAttendeeStatus.Valid, IsVip = false },
        ];
        var names = approved?.Split(',') ?? [];
        rows.ForEach(r => r.IsApproved = names.Contains(r.Name, StringComparer.Ordinal));
        return rows;
    }
}

internal sealed class WidgetGalleryViewModel
{
    public required Guid CurrentUserId { get; init; }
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
