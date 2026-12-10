using Humans.Backdoor.Models;
using Humans.Backdoor.Services;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.Extensions.Localization;

namespace Humans.Backdoor.Controllers;

/// <summary>
/// A freshly created plaintext rides one redirect in TempData and is shown once. It is never stored, so a lost key is
/// rotated, not recovered.
/// Anyone a <see cref="BackdoorScope"/> admits makes, rotates and revokes their own keys here. Board and Admin read
/// every key (whose it is, never the key itself); only Admin creates, rotates or revokes someone else's. The admin
/// nav links it for Admin and Board; the connection-approved notification links it for the person who approved.
/// </summary>
[Route("Backdoor")]
internal sealed class BackdoorController(
    IBackdoorApiKeyService keys,
    IBackdoorConnectionService connections,
    IUserService users,
    IAuthorizationService authorization,
    IStringLocalizer<BackdoorResource> localizer) : HumansControllerBase(users)
{
    private const string NewKeyTempDataKey = "BackdoorNewKey";

    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        if (GetCurrentUserId() is not { } meId) return NotFound();

        if (!await SeesEveryKeyAsync() && !await keys.MayConnectAsync(meId)) return Forbid();

        return View(await BuildViewModelAsync(meId, TempData[NewKeyTempDataKey] as string));
    }

    /// <summary>
    /// What a browser sees at the MCP address: an explanation for the person, who is never signed in here. Only a GET
    /// that asks for HTML matches; every MCP call and any other GET reaches the endpoint exactly as before.
    /// </summary>
    [HttpGet(Section.McpPath)]
    [AcceptsHtml]
    [AllowAnonymous]
    public IActionResult McpAddress() => View(nameof(McpAddress), Section.McpResource(Request));

    /// <summary>No owner means the caller's own key; naming someone else is Admin-only.</summary>
    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(Guid? ownerUserId, string label)
    {
        if (GetCurrentUserId() is not { } actorId) return NotFound();

        var owner = ownerUserId ?? actorId;
        var result = await keys.CreateAsync(owner, label ?? string.Empty, User);
        return RedirectAfter(result);
    }

    [HttpPost("{id:guid}/Rotate")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rotate(Guid id)
    {
        if (GetCurrentUserId() is null) return NotFound();

        var result = await keys.RotateAsync(id, User);
        return RedirectAfter(result);
    }

    [HttpPost("{id:guid}/Revoke")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Revoke(Guid id)
    {
        if (GetCurrentUserId() is null) return NotFound();

        if (await keys.RevokeAsync(id, User) is { } error)
            SetError(localizer[$"Backdoor_Error_{error}"]);
        else
            SetSuccess(localizer["Backdoor_Revoked"]);

        return RedirectToAction(nameof(Index));
    }

    /// <summary>Your own connections always; anyone's only as a full Admin. Someone else's reads as missing.</summary>
    [HttpPost("Connections/{id:guid}/Revoke")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RevokeConnection(Guid id)
    {
        if (GetCurrentUserId() is null) return NotFound();

        if (await connections.RevokeAsync(id, User))
            SetSuccess(localizer["Backdoor_Connections_Revoked"]);
        else
            SetError(localizer["Backdoor_Connections_Error_NotFound"]);

        return RedirectToAction(nameof(Index));
    }

    private IActionResult RedirectAfter(BackdoorKeyCreateResult result)
    {
        if (result.Succeeded)
        {
            TempData[NewKeyTempDataKey] = result.PlaintextKey;
            SetSuccess(localizer["Backdoor_Created_Flash"]);
        }
        else
        {
            SetError(localizer[$"Backdoor_Error_{result.Error}"]);
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<bool> SeesEveryKeyAsync() => (await authorization.AuthorizeAsync(User, PolicyNames.BoardOrAdmin)).Succeeded;

    private async Task<bool> IsAdminAsync() => (await authorization.AuthorizeAsync(User, PolicyNames.AdminOnly)).Succeeded;

    private async Task<BackdoorKeysViewModel> BuildViewModelAsync(
        Guid viewerId, string? newPlaintextKey)
    {
        var rows = await keys.ListAsync(User);
        var seesEveryKey = await SeesEveryKeyAsync();
        var isAdmin = await IsAdminAsync();
        var connectionRows = await connections.ListAsync(User);

        return new BackdoorKeysViewModel
        {
            Keys = [.. rows.OrderByDescending(r => r.CreatedAt)],
            EligibleUsers = isAdmin ? await OwnerCandidatesAsync() : [],
            NewPlaintextKey = newPlaintextKey,
            ShortKeyLifetimeDays = (int)BackdoorApiKeyService.ShortKeyLifetime.TotalDays,
            ShowsOwners = seesEveryKey,
            ShowsKeys = seesEveryKey || await keys.IsEligibleAsync(viewerId),
            Connections = [.. connectionRows.OrderByDescending(c => c.CreatedAt)],
            McpAddress = Section.McpResource(Request),
        };
    }

    /// <summary>Admin creates keys for Admin and Board members; anyone else a scope admits makes their own key.</summary>
    private async Task<IReadOnlyList<BackdoorKeyCandidate>> OwnerCandidatesAsync()
    {
        var eligibleIds = await keys.GetOwnerCandidatesAsync();
        var infos = await UserService.GetUserInfosAsync(eligibleIds);

        return
        [
            .. infos
                .Select(kv => new BackdoorKeyCandidate(kv.Key, kv.Value.BurnerName))
                .OrderBy(c => c.DisplayName, StringComparer.CurrentCulture)
        ];
    }
}

/// <summary>Matches only a request whose Accept header asks for HTML, as a browser's does and an MCP client's never does.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AcceptsHtmlAttribute : Attribute, IActionConstraint
{
    public int Order => 0;

    public bool Accept(ActionConstraintContext context) =>
        context.RouteContext.HttpContext.Request.GetTypedHeaders().Accept
            .Any(a => a.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase));
}
