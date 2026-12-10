using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Base.Extensions;
using Humans.Base.Interfaces;
using Humans.Email.Contracts;
using Humans.Governance.Domain;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime;

namespace Humans.Governance.Controllers;

/// <summary>
/// General Assemblies and their agendas. Editing is <see cref="PolicyNames.BoardOrAdmin"/>;
/// announcing emails the association, so it is <see cref="PolicyNames.AdminOnly"/>. Once
/// announced, Board edits to the agenda show to members at once, by design: the agenda stays
/// editable and every edit is audited. Admin routes are localization-exempt.
/// </summary>
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Governance/Assembly/Admin")]
internal sealed class GovernanceAssemblyAdminController(
    IUserService userService,
    IAssemblyVoteService voteService,
    IOrgTimeZone orgTimeZone,
    IClock clock,
    ILogger<GovernanceAssemblyAdminController> logger) : HumansControllerBase(userService)
{
    private const string IndexView = "~/Views/Governance/Assembly/Admin/Index.cshtml";
    private const string EditView = "~/Views/Governance/Assembly/Admin/Edit.cshtml";
    private const string TranslateAction = "save-translate";
    private const string VotingOpenedLock = "Voting has opened, so the start time can no longer change.";

    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var assemblies = (await voteService.GetAssembliesAsync()).OrderBy(a => a.StartsAt).ToList();
        var today = clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Date;
        bool IsEarlierDay(GeneralAssemblyListItem a) => a.StartsAt.InZone(orgTimeZone.Zone).Date < today;
        return View(IndexView, new GeneralAssemblyListViewModel(
            [.. assemblies.Where(a => !IsEarlierDay(a))],
            [.. assemblies.Where(IsEarlierDay)]));
    }

    [HttpGet("Create")]
    public IActionResult Create() => View(EditView, new GeneralAssemblyFormViewModel
    {
        // Today at 19:00, so the picker opens on a real date instead of year 1.
        StartsAt = clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Date.At(new LocalTime(19, 0)).ToDateTimeUnspecified()
    });

    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(GeneralAssemblyFormViewModel model, string? submitAction)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        var assemblyId = ModelState.IsValid
            ? await voteService.CreateAssemblyAsync(model.ToDraft(orgTimeZone.Zone), actorId)
            : null;
        if (assemblyId is null)
        {
            SetError("That assembly was rejected — it needs a start time and a place.");
            return View(EditView, model);
        }

        // Saved already, so a translation failure reports rather than re-rendering as unsaved.
        if (IsTranslate(submitAction))
            await TranslateAsync(assemblyId.Value, actorId, "Assembly created");
        else
            SetSuccess("Assembly created. Add its agenda items below.");

        return RedirectToAction(nameof(Edit), new { assemblyId = assemblyId.Value });
    }

    [HttpGet("{assemblyId:guid}/Edit")]
    public async Task<IActionResult> Edit(Guid assemblyId)
    {
        var draft = await voteService.GetAssemblyDraftAsync(assemblyId);
        if (draft is null) return NotFound();

        return await EditFormAsync(GeneralAssemblyFormViewModel.FromDraft(assemblyId, draft, orgTimeZone.Zone));
    }

    [HttpPost("{assemblyId:guid}/Edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        Guid assemblyId, GeneralAssemblyFormViewModel model, string? submitAction)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        model.AssemblyId = assemblyId;
        var result = ModelState.IsValid
            ? await voteService.UpdateAssemblyAsync(assemblyId, model.ToDraft(orgTimeZone.Zone), actorId)
            : AssemblyVoteActionResult.Invalid;

        switch (result)
        {
            case AssemblyVoteActionResult.Ok when IsTranslate(submitAction):
                await TranslateAsync(assemblyId, actorId, "Assembly updated");
                return RedirectToAction(nameof(Edit), new { assemblyId });
            case AssemblyVoteActionResult.Ok:
                SetSuccess("Assembly updated.");
                return RedirectToAction(nameof(Edit), new { assemblyId });
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            case AssemblyVoteActionResult.WrongState:
                SetError(VotingOpenedLock);
                return await EditFormAsync(model);
            default:
                SetError("That assembly was rejected — it needs a start time and a place.");
                return await EditFormAsync(model);
        }
    }

    [HttpPost("{assemblyId:guid}/Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid assemblyId)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        switch (await voteService.DeleteAssemblyAsync(assemblyId, actorId))
        {
            case AssemblyVoteActionResult.Ok:
                SetSuccess("Assembly deleted.");
                return RedirectToAction(nameof(Index));
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            default:
                SetError("Remove or move its agenda items first.");
                return RedirectToAction(nameof(Edit), new { assemblyId });
        }
    }

    [HttpPost("{assemblyId:guid}/Announce")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> Announce(Guid assemblyId, IndicativeAudience audience)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        var (result, recipients) = await voteService.AnnounceAsync(assemblyId, audience, actorId);
        switch (result)
        {
            case AssemblyVoteActionResult.Ok:
                SetSuccess($"Announced. The audience is {recipients} member(s); those already sent this exact text are not mailed again.");
                break;
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            case AssemblyVoteActionResult.WrongState:
                SetError("Voting has opened, so the agenda is not announced again.");
                break;
            default:
                SetError("Pick who to email.");
                break;
        }

        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    /// <summary>The announcement as the signed-in admin would get it, for the preview dialog. Sends nothing.</summary>
    [HttpGet("{assemblyId:guid}/AnnouncePreview")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> AnnouncePreview(
        Guid assemblyId, [FromServices] IEmailPreviewService previews)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        if (await voteService.GetAnnouncementAsync(assemblyId, actorId) is not { } message) return NotFound();
        var preview = previews.RenderSystemMessage(message);
        return Json(new { subject = preview.Subject, html = preview.HtmlBody });
    }

    /// <summary>Mails the announcement to the signed-in admin only; members still see nothing.</summary>
    [HttpPost("{assemblyId:guid}/AnnounceToMe")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> AnnounceToMe(Guid assemblyId)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        if (await voteService.MailAnnouncementToAsync(assemblyId, actorId) is { } address)
            SetSuccess($"Sent to {address} only. Nothing was announced to members.");
        else
            SetError("Not sent: your account has no email address.");

        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    /// <summary>The voting-opened email as the signed-in admin would get it, for the preview dialog. Sends nothing.</summary>
    [HttpGet("{assemblyId:guid}/VotingOpenedPreview")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> VotingOpenedPreview(
        Guid assemblyId, [FromServices] IEmailPreviewService previews)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        if (await voteService.GetVotingOpenedAsync(assemblyId, actorId) is not { } message) return NotFound();
        var preview = previews.RenderSystemMessage(message);
        return Json(new { subject = preview.Subject, html = preview.HtmlBody });
    }

    /// <summary>Mails the voting-opened email to the signed-in admin only; nothing opens.</summary>
    [HttpPost("{assemblyId:guid}/VotingOpenedToMe")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> VotingOpenedToMe(Guid assemblyId)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        if (await voteService.MailVotingOpenedToAsync(assemblyId, actorId) is { } address)
            SetSuccess($"Sent to {address} only. Voting was not opened and nobody else was emailed.");
        else
            SetError("Not sent: your account has no email address.");

        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    /// <summary>Opens every draft item in agenda order through the per-vote Open, stopping at the first refusal.</summary>
    [HttpPost("{assemblyId:guid}/OpenVoting")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> OpenVoting(Guid assemblyId, bool boardOnly)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        var (result, refusedItem, earlierItem, opened) = await voteService.OpenAgendaAsync(assemblyId, boardOnly, actorId);
        switch (result)
        {
            case AssemblyVoteActionResult.Ok:
                SetSuccess(opened == 0 ? "No draft items to open."
                    : boardOnly ? $"Opened {opened} item(s) and emailed the Board only. Voting is open for everyone; nobody else has been told."
                    : $"Opened {opened} item(s) and emailed their electorate.");
                break;
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            case AssemblyVoteActionResult.NotAnnounced:
                SetError("Announce the agenda before a Board-only opening: members cannot find votes on an unpublished agenda.");
                break;
            default:
                SetError($"Opened {opened} item(s), then stopped at “{refusedItem}”: "
                         + GovernanceVotesAdminController.OpenRefusal(result, earlierItem));
                break;
        }

        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    /// <summary>Tells the whole electorate that voting is open, after an opening that mailed the Board only.</summary>
    [HttpPost("{assemblyId:guid}/MailVotingOpened")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> MailVotingOpened(Guid assemblyId)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        var (result, recipients) = await voteService.MailAgendaOpenedAsync(assemblyId, actorId);
        switch (result)
        {
            case AssemblyVoteActionResult.Ok:
                SetSuccess($"Emailed the electorate of the open items: {recipients} member(s); those already sent this exact text are not mailed again.");
                break;
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            default:
                SetError("No item is open, so there is nothing to tell the electorate.");
                break;
        }

        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    [HttpPost("{assemblyId:guid}/StopVoting")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> StopVoting(Guid assemblyId)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        var (result, stopped) = await voteService.StopAgendaAsync(assemblyId, actorId);
        if (result == AssemblyVoteActionResult.NotFound) return NotFound();

        SetSuccess($"Stopped voting on {stopped} item(s).");
        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    /// <summary>TEMPORARY (December 2026 test GA): fixes the seat count of an open election.</summary>
    [HttpPost("{assemblyId:guid}/Items/{voteId:guid}/Seats")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> ChangeSeats(Guid assemblyId, Guid voteId, int seats)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        var result = await voteService.ChangeSeatsAsync(voteId, seats, actorId);
        switch (result)
        {
            case AssemblyVoteActionResult.Ok:
                SetSuccess($"Seats changed to {seats}. Ballots already cast stay valid.");
                break;
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            case AssemblyVoteActionResult.WrongState:
                SetError("Only an open election's seats can be changed here; edit a draft instead.");
                break;
            default:
                SetError("Seats must be 1 or more.");
                break;
        }

        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    [HttpPost("{assemblyId:guid}/Items/{voteId:guid}/Options")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> AddOption(Guid assemblyId, Guid voteId, string? name, Guid? userId)
    {
        if (GetCurrentUserId() is not { } actorId) return Challenge();

        var result = await voteService.AddOptionAsync(voteId, name, userId, actorId);
        switch (result)
        {
            case AssemblyVoteActionResult.Ok:
                SetSuccess("Candidate added. Ballots already cast leave them off, which counts against them until the voter changes their ballot.");
                break;
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            case AssemblyVoteActionResult.WrongState:
                SetError("Candidates can only be added to an open election; edit a draft instead.");
                break;
            case AssemblyVoteActionResult.ChainLocked:
                SetError("A later election of this assembly has already opened, so this one can no longer change.");
                break;
            case AssemblyVoteActionResult.CandidateUnderTwoKeys:
            case AssemblyVoteActionResult.KeyForTwoCandidates:
                SetError("That member already stands in this assembly under a different key, or the key belongs to another member.");
                break;
            default:
                SetError("Give the candidate a name or pick a member who is not already standing.");
                break;
        }

        return RedirectToAction(nameof(Edit), new { assemblyId });
    }

    private static bool IsTranslate(string? submitAction) =>
        string.Equals(submitAction, TranslateAction, StringComparison.Ordinal);

    /// <summary>Fills blank intro cultures and flashes what happened. Never throws: the assembly is already saved.</summary>
    private async Task TranslateAsync(Guid assemblyId, Guid actorId, string saved)
    {
        try
        {
            var filled = await voteService.PreFillAssemblyTranslationsAsync(
                assemblyId, CultureCatalog.SupportedCultureCodes, actorId);
            SetSuccess(filled > 0
                ? $"{saved}; {filled} missing translation(s) pre-filled — review them before announcing."
                : $"{saved} — no missing translations to fill.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "General assembly {AssemblyId}: translation pre-fill failed", assemblyId);
            SetError($"{saved}, but translation failed: {ex.Message}");
        }
    }

    private async Task<IActionResult> EditFormAsync(GeneralAssemblyFormViewModel model)
    {
        if (model.AssemblyId is { } id)
        {
            model.Agenda = await voteService.GetAgendaAsync(id, viewerIsBoardOrAdmin: true);
            model.Participation = (await voteService.GetAllForAdminAsync())
                .Where(v => v.GeneralAssemblyId == id)
                .ToDictionary(v => v.Id, v => v.Participation);
        }
        return View(EditView, model);
    }
}
