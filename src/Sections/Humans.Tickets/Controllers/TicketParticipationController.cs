using Humans.Base.Attributes;
using Humans.Base.Controllers;
using Humans.Settings.Contracts;
using Humans.Tickets.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Tickets.Controllers;

/// <summary>Owner-only: every action acts on the signed-in member.</summary>
[Authorize]
[Route("Tickets")]
internal sealed class TicketParticipationController(
    IEventParticipationManagement participations,
    ISettingsService settingsService,
    IUserService userService,
    IStringLocalizer<TicketsResource> localizer,
    ILogger<TicketParticipationController> logger) : HumansControllerBase(userService)
{
    [HttpPost("DeclareNotAttending")]
    [ValidateAntiForgeryToken]
    [AllowBeforeActiveMembership]
    public async Task<IActionResult> DeclareNotAttending()
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();

        try
        {
            var eventSettingsId = GetActiveEventId();
            if (eventSettingsId is null)
            {
                return Redirect("/");
            }

            if (await participations.DeclareNotAttendingAsync(userId, eventSettingsId.Value))
                SetSuccess(localizer["Tickets_NotAttending_Declared"].Value);
            else
                SetError(localizer["Tickets_NotAttending_AlreadyAttended"].Value);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to declare not attending for user {UserId}", userId);
            SetError(localizer["Tickets_NotAttending_Failed"].Value);
        }

        return Redirect("/");
    }

    [HttpPost("UndoNotAttending")]
    [ValidateAntiForgeryToken]
    [AllowBeforeActiveMembership]
    public async Task<IActionResult> UndoNotAttending()
    {
        if (GetCurrentUserId() is not { } userId) return Challenge();

        try
        {
            var eventSettingsId = GetActiveEventId();
            if (eventSettingsId is null)
            {
                return Redirect("/");
            }

            if (await participations.UndoNotAttendingAsync(userId, eventSettingsId.Value))
                SetSuccess(localizer["Tickets_NotAttending_Undone"].Value);
            else
                SetError(localizer["Tickets_NotAttending_UndoFailed"].Value);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to undo not attending for user {UserId}", userId);
            SetError(localizer["Tickets_NotAttending_Failed"].Value);
        }

        return Redirect("/");
    }

    private Guid? GetActiveEventId()
    {
        if (settingsService.GetActiveEventSettings() is { } activeEvent)
        {
            return activeEvent.Id;
        }

        SetError(localizer["Tickets_NotAttending_NoActiveEvent"].Value);
        return null;
    }
}
