using Humans.Email.Services;
using Humans.Base.Configuration;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Email.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Humans.Users.Contracts;

namespace Humans.Email.Controllers;

[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("Email")]
internal sealed class EmailController(
    IUserService userService,
    IEmailOutboxManagement outboxService,
    ILogger<EmailController> logger,
    IOptions<EmailSettings> emailSettings) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public IActionResult Index()
    {
        return RedirectToAction(nameof(EmailOutbox));
    }

    [HttpGet("EmailOutbox")]
    public async Task<IActionResult> EmailOutbox()
    {
        var stats = await outboxService.GetOutboxStatsAsync();
        var dailyCounts = await outboxService.GetDailySendCountsAsync();

        var viewModel = new EmailOutboxViewModel(
            stats,
            emailSettings.Value.OutboxBatchSize,
            dailyCounts.ByDay.OrderByDescending(r => r.Date).ToList(),
            dailyCounts.TopTemplates);

        return View(viewModel);
    }

    [HttpGet("EmailOutbox/BackfillDailyCounts")]
    public async Task<IActionResult> BackfillDailyCountsPreview()
    {
        var preview = await outboxService.PreviewDailySendCountBackfillAsync();
        return View(preview);
    }

    [HttpPost("EmailOutbox/BackfillDailyCounts")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BackfillDailyCounts()
    {
        var added = await outboxService.BackfillDailySendCountsAsync();
        logger.LogInformation("Admin {AdminId} backfilled {Count} daily send count row(s)", User.Identity?.Name, added);

        SetSuccess($"Backfilled {added} daily send count row(s) from outbox history.");
        return RedirectToAction(nameof(EmailOutbox));
    }

    /// <summary>Posted from the /Settings#email tab.</summary>
    [HttpPost("EmailOutbox/Pause")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PauseEmailSending()
    {
        await outboxService.SetEmailPausedAsync(true);
        logger.LogInformation("Admin {AdminId} paused email sending", User.Identity?.Name);
        SetSuccess("Email sending paused.");
        return Redirect("/Settings#email");
    }

    /// <summary>Posted from the /Settings#email tab.</summary>
    [HttpPost("EmailOutbox/Resume")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResumeEmailSending()
    {
        await outboxService.SetEmailPausedAsync(false);
        logger.LogInformation("Admin {AdminId} resumed email sending", User.Identity?.Name);
        SetSuccess("Email sending resumed.");
        return Redirect("/Settings#email");
    }

    [HttpPost("EmailOutbox/Retry/{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RetryEmailOutboxMessage(Guid id)
    {
        var recipient = await outboxService.RetryMessageAsync(id);
        if (recipient is null) return NotFound();

        SetSuccess($"Message to {recipient} queued for retry.");
        return RedirectToAction(nameof(EmailOutbox));
    }

    [HttpPost("EmailOutbox/Discard/{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DiscardEmailOutboxMessage(Guid id)
    {
        var recipient = await outboxService.DiscardMessageAsync(id);
        if (recipient is null) return NotFound();

        SetSuccess($"Message to {recipient} discarded.");
        return RedirectToAction(nameof(EmailOutbox));
    }

    [HttpGet("EmailPreview")]
    public IActionResult EmailPreview([FromServices] IEmailPreviewManagement previews)
    {
        return View(new EmailPreviewViewModel { Previews = previews.RenderGallery(), FromAddress = emailSettings.Value.FromAddress });
    }
}
