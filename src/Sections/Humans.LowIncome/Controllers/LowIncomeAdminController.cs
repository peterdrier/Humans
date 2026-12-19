using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Grants.Contracts;
using Humans.LowIncome.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.LowIncome.Controllers;

/// <summary>
/// <see cref="LowIncomeService"/> checks the Admin; Grants does the work (row, audit, the person's notice) under the open
/// program whose source key is <see cref="Section.SourceKey"/>.
/// </summary>
[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("LowIncome/Admin")]
internal sealed class LowIncomeAdminController(
    LowIncomeService lowIncome,
    IUserService users,
    ILogger<LowIncomeAdminController> logger) : HumansControllerBase(users)
{
    private const string NoProgram =
        "There is no open Grants program for Low Income. Create one under Grants → Programs, issued by another section with source key \"" +
        Section.SourceKey + "\".";

    [HttpGet("")]
    public IActionResult Index() => View();

    [HttpPost("Grant")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Grant(Guid? userId) =>
        ActAsync(nameof(Grant), userId, async person =>
        {
            var result = await lowIncome.GiveAsync(person);
            return result.Succeeded ? (true, "Low Income grant given") : (false, RefusalMessage(result.Refusal));
        });

    [HttpPost("Remove")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Remove(Guid? userId, string? reason) =>
        ActAsync(nameof(Remove), userId, async person =>
        {
            var result = await lowIncome.RemoveAsync(person, reason);
            if (!result.Succeeded) return (false, RefusalMessage(result.Refusal));
            return result.Revoked ? (true, "Low Income grant removed") : (false, "That person holds no Low Income grant.");
        });

    private static string RefusalMessage(GrantWriteRefusal refusal) => refusal switch
    {
        GrantWriteRefusal.NoOpenProgram => NoProgram,
        GrantWriteRefusal.ReasonTooLong => "The reason is too long.",
        GrantWriteRefusal.RecipientUnavailable => "That person is no longer available.",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown grant write refusal."),
    };

    private async Task<IActionResult> ActAsync(
        string action, Guid? userId, Func<Guid, Task<(bool Ok, string Message)>> act)
    {
        if (userId is not { } person)
        {
            SetError("Pick a person first.");
            return RedirectToAction(nameof(Index));
        }

        var (ok, message) = await act(person);
        if (ok)
            SetSuccess(message);
        else
        {
            logger.LogWarning("Low Income {Action} refused for person {UserId}: {Reason}", action, person, message);
            SetError(message);
        }
        return RedirectToAction(nameof(Index));
    }
}
