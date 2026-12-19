using Humans.Base.Attributes;
using Humans.Base.Controllers;
using Humans.Email.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Email.Controllers;

[Authorize]
internal sealed class MemberOutboxController(
    IUserService userService,
    IEmailOutboxManagement outbox) : HumansControllerBase(userService)
{
    /// <summary>Never takes a user id.</summary>
    [HttpGet("Email/Outbox")]
    [AllowBeforeActiveMembership]
    public async Task<IActionResult> MyOutbox()
    {
        if (GetCurrentUserId() is not { } userId)
            return Challenge();

        var messages = await outbox.GetMessagesForUserAsync(userId);
        return View("Outbox", messages);
    }

    [Authorize(Policy = UsersPolicies.Read)]
    [HttpGet("Email/Admin/{id:guid}/Outbox")]
    public async Task<IActionResult> AdminOutbox(Guid id)
    {
        var messages = await outbox.GetMessagesForUserAsync(id);

        ViewBag.HumanId = id;
        return View("Outbox", messages);
    }
}
