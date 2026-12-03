using Humans.Backdoor.Models;
using Humans.Backdoor.OAuth;
using Humans.Backdoor.Services;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var (userMissing, me) = await RequireCurrentUserAsync(ct);
        if (userMissing is not null) return userMissing;

        if (!await SeesEveryKeyAsync() && !await keys.MayConnectAsync(me.Id, ct)) return Forbid();

        return View(await BuildViewModelAsync(me.Id, TempData[NewKeyTempDataKey] as string, ct));
    }

    /// <summary>No owner means the caller's own key; naming someone else is Admin-only.</summary>
    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(Guid? ownerUserId, string label, CancellationToken ct)
    {
        var (userMissing, actor) = await RequireCurrentUserAsync(ct);
        if (userMissing is not null) return userMissing;

        var owner = ownerUserId ?? actor.Id;
        var result = await keys.CreateAsync(owner, label ?? string.Empty, User, ct);
        return RedirectAfter(result);
    }

    [HttpPost("{id:guid}/Rotate")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rotate(Guid id, CancellationToken ct)
    {
        var (userMissing, _) = await RequireCurrentUserAsync(ct);
        if (userMissing is not null) return userMissing;

        var result = await keys.RotateAsync(id, User, ct);
        return RedirectAfter(result);
    }

    [HttpPost("{id:guid}/Revoke")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var (userMissing, _) = await RequireCurrentUserAsync(ct);
        if (userMissing is not null) return userMissing;

        if (await keys.RevokeAsync(id, User, ct) is { } error)
            SetError(localizer[$"Backdoor_Error_{error}"]);
        else
            SetSuccess(localizer["Backdoor_Revoked"]);

        return RedirectToAction(nameof(Index));
    }

    /// <summary>Your own connections always; anyone's only as a full Admin. Someone else's reads as missing.</summary>
    [HttpPost("Connections/{id:guid}/Revoke")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RevokeConnection(Guid id, CancellationToken ct)
    {
        var (userMissing, _) = await RequireCurrentUserAsync(ct);
        if (userMissing is not null) return userMissing;

        if (await connections.RevokeAsync(id, User, ct))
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

    private async Task<bool> SeesEveryKeyAsync() =>
        (await authorization.AuthorizeAsync(User, PolicyNames.BoardOrAdmin)).Succeeded;

    private async Task<bool> IsAdminAsync() =>
        (await authorization.AuthorizeAsync(User, PolicyNames.AdminOnly)).Succeeded;

    private async Task<BackdoorKeysViewModel> BuildViewModelAsync(
        Guid viewerId, string? newPlaintextKey, CancellationToken ct)
    {
        var rows = await keys.ListAsync(User, ct);
        var seesEveryKey = await SeesEveryKeyAsync();
        var isAdmin = await IsAdminAsync();
        var connectionRows = await connections.ListAsync(User, ct);

        return new BackdoorKeysViewModel
        {
            Keys = [.. rows.OrderByDescending(r => r.CreatedAt)],
            EligibleUsers = isAdmin ? await OwnerCandidatesAsync(ct) : [],
            NewPlaintextKey = newPlaintextKey,
            ShortKeyLifetimeDays = (int)BackdoorApiKeyService.ShortKeyLifetime.TotalDays,
            ShowsOwners = seesEveryKey,
            ShowsKeys = seesEveryKey || await keys.IsEligibleAsync(viewerId, ct),
            Connections = [.. connectionRows.OrderByDescending(c => c.CreatedAt)],
            McpAddress = Section.McpResource(Request),
            ClaudeClientId = BackdoorOAuthClients.Claude.ClientId,
        };
    }

    /// <summary>Admin creates keys for Admin and Board members; anyone else a scope admits makes their own key.</summary>
    private async Task<IReadOnlyList<BackdoorKeyCandidate>> OwnerCandidatesAsync(CancellationToken ct)
    {
        var eligibleIds = await keys.GetOwnerCandidatesAsync(ct);
        var infos = await UserService.GetUserInfosAsync(eligibleIds, ct);

        return [.. eligibleIds
            .Select(id => new BackdoorKeyCandidate(id, infos[id].BurnerName))
            .OrderBy(c => c.DisplayName, StringComparer.CurrentCulture)];
    }
}
