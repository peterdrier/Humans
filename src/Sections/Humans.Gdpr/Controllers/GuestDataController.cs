using Humans.Base.Controllers;
using Humans.Base.Extensions;
using Humans.Base;
using Humans.Gdpr.Contracts;
using Humans.Gdpr.Models;
using Humans.Gdpr.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Gdpr.Controllers;

[Authorize]
internal sealed class GuestDataController(
    IUserService userService,
    IGdprService gdprService,
    IAccountDeletionService accountDeletionService,
    IClock clock,
    ILogger<GuestDataController> logger,
    IStringLocalizer<SharedResource> sharedLocalizer,
    IStringLocalizer<GdprResource> localizer) : HumansControllerBase(userService)
{
    [HttpGet("Gdpr/Guest/DownloadData")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> DownloadData()
    {
        if (GetCurrentUserId() is not { } userId)
            return Challenge();

        try
        {
            var export = await gdprService.ExportForUserAsync(userId);

            var bytes = GdprExportSerializer.Serialize(export);
            var fileName = $"nobodies-data-export-{clock.GetCurrentInstant().ToDateTimeUtc().ToInvariantDate()}.json";

            return File(bytes, "application/json", fileName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to export data for user {UserId}", userId);
            SetError(sharedLocalizer["Error_TryAgainLater"].Value);
            return RedirectToAction("Index", "Guest");
        }
    }

    [HttpPost("Gdpr/Guest/RequestDeletion")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestDeletion()
    {
        if (GetCurrentUserId() is not { } userId)
            return Challenge();

        try
        {
            var flash = DeletionRequestFlash.From(await accountDeletionService.RequestDeletionAsync(userId));
            if (flash.Success)
                SetSuccess(flash.Format(localizer));
            else
                SetError(flash.Format(localizer));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process deletion request for user {UserId}", userId);
            SetError(localizer["Gdpr_Deletion_RequestFailed"].Value);
        }

        return RedirectToAction("Index", "Guest");
    }

    [HttpPost("Gdpr/Guest/CancelDeletion")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelDeletion()
    {
        if (GetCurrentUserId() is not { } userId)
            return Challenge();

        var result = await accountDeletionService.CancelDeletionAsync(userId);
        if (!result.Success)
        {
            SetError(string.Equals(result.ErrorKey, "NoDeletionPending", StringComparison.Ordinal)
                ? localizer["Gdpr_Deletion_NotPending"].Value
                : localizer["Gdpr_Guest_CancelDeletionFailed"].Value);
            return RedirectToAction("Index", "Guest");
        }

        SetSuccess(localizer["Gdpr_Deletion_Cancelled"].Value);
        return RedirectToAction("Index", "Guest");
    }
}
