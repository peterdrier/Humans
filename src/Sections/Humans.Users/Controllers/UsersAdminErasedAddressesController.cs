using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Users.Models;
using Humans.Users.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Users.Controllers;

/// <summary>
/// The erased list: how many addresses it holds, a check for one address, and taking one off when the Board lets a
/// person come back. Checks are posted so the typed address never lands in a URL or a request log.
/// </summary>
[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("Users/Admin/ErasedAddresses")]
internal sealed class UsersAdminErasedAddressesController(
    IUserManagement userService,
    ErasedAddressService erasedAddresses) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index() =>
        View(await BuildAsync(check: null));

    [HttpPost("Check")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Check(string? email)
    {
        email = email?.Trim();
        if (string.IsNullOrEmpty(email))
            return RedirectToAction(nameof(Index));

        var erasedOn = await erasedAddresses.GetErasedOnAsync(email);
        return View(nameof(Index), await BuildAsync(new ErasedAddressCheck(email, erasedOn)));
    }

    [HttpPost("Remove")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Remove(string? email)
    {
        var (error, admin) = await RequireCurrentUserAsync();
        if (error is not null) return error;

        if (!string.IsNullOrWhiteSpace(email) && await erasedAddresses.RemoveAsync(email.Trim(), admin.Id))
            SetSuccess("Removed from the list. That address can sign up or be imported again.");
        else
            SetError("That address is not on the list.");
        return RedirectToAction(nameof(Index));
    }

    private async Task<ErasedAddressesViewModel> BuildAsync(ErasedAddressCheck? check)
    {
        var rows = (await erasedAddresses.GetAllAsync())
            .OrderByDescending(r => r.ErasedOn)
            .Select(r => new ErasedAddressRow(ErasedAddressService.ShortFingerprint(r.Fingerprint), r.ErasedOn))
            .ToList();
        return new ErasedAddressesViewModel(rows, check);
    }
}
