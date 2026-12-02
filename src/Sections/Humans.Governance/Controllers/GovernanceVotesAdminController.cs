using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Base.Controllers;
using Humans.Base.Extensions;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Governance.Controllers;

/// <summary>
/// Drafting is <see cref="PolicyNames.BoardOrAdmin"/>; every lifecycle action that changes what
/// the electorate sees or reads the embargoed tally is <see cref="PolicyNames.AdminOnly"/>.
/// Admin routes are localization-exempt, so flash and validation text here is plain English.
/// </summary>
[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Governance/Votes/Admin")]
internal sealed class GovernanceVotesAdminController(
    IUserService userService,
    IAssemblyVoteService voteService,
    IOrgTimeZone orgTimeZone,
    IStringLocalizer<GovernanceResource> localizer,
    ILogger<GovernanceVotesAdminController> logger) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var votes = await voteService.GetAllForAdminAsync(ct);
        return View("~/Views/Governance/Votes/Admin/Index.cshtml", votes.OrderByDescending(v => v.ClosesAt).ToList());
    }

    /// <summary>The assembly's "Add item" link preselects it and the next agenda position.</summary>
    [HttpGet("Create")]
    public Task<IActionResult> Create(Guid? assemblyId, int? agendaOrder, CancellationToken ct) =>
        FormAsync(CreateView, new AssemblyVoteDraftFormViewModel { GeneralAssemblyId = assemblyId, AgendaOrder = agendaOrder }, ct);

    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        AssemblyVoteDraftFormViewModel model, string? submitAction, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        if (!ModelState.IsValid)
        {
            SetError(BindingProblem());
            return await FormAsync(CreateView, model, ct);
        }

        ApplyRole(model);
        var draft = model.ToDraft(orgTimeZone.Zone);
        var (voteId, result) = await voteService.CreateDraftAsync(draft, actor.Id, ct);
        if (voteId is null)
        {
            SetError(result == AssemblyVoteActionResult.ChainLocked
                ? ChainLockedMessage
                : await voteService.FindDraftProblemAsync(draft, ct) ?? NotSaved);
            return await FormAsync(CreateView, model, ct);
        }

        // The draft is saved at this point — a translation failure must not re-render the form
        // as unsaved, or a re-submit would create a second draft. It reports and redirects.
        if (IsTranslate(submitAction))
        {
            await TranslateAsync(voteId.Value, actor.Id, "Draft created", ct);
            return RedirectToAction(nameof(Edit), new { voteId = voteId.Value });
        }

        SetSuccess("Draft created.");
        return BackToList(model);
    }

    [HttpGet("{voteId:guid}/Edit")]
    public async Task<IActionResult> Edit(Guid voteId, CancellationToken ct)
    {
        var draft = await voteService.GetDraftAsync(voteId, ct);
        if (draft is null) return NotFound();

        return await FormAsync(EditView, AssemblyVoteDraftFormViewModel.FromDraft(voteId, draft, orgTimeZone.Zone), ct);
    }

    [HttpPost("{voteId:guid}/Edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        Guid voteId, AssemblyVoteDraftFormViewModel model, string? submitAction, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        if (!ModelState.IsValid)
            return await RedisplayEditAsync(voteId, model, BindingProblem(), ct);

        ApplyRole(model);
        var draft = model.ToDraft(orgTimeZone.Zone);
        var result = await voteService.UpdateDraftAsync(voteId, draft, actor.Id, ct);
        if (result == AssemblyVoteActionResult.Ok && IsTranslate(submitAction))
        {
            // Saved already, so a translation failure reports rather than re-rendering.
            await TranslateAsync(voteId, actor.Id, "Draft updated", ct);
            return RedirectToAction(nameof(Edit), new { voteId });
        }

        switch (result)
        {
            case AssemblyVoteActionResult.Ok:
                SetSuccess("Draft updated.");
                return BackToList(model);
            case AssemblyVoteActionResult.NotFound:
                return NotFound();
            case AssemblyVoteActionResult.WrongState:
                return await RedisplayEditAsync(voteId, model, "This vote is no longer a draft — content is locked once it opens.", ct);
            case AssemblyVoteActionResult.ChainLocked:
                return await RedisplayEditAsync(voteId, model, ChainLockedMessage, ct);
            default:
                return await RedisplayEditAsync(
                    voteId, model, await voteService.FindDraftProblemAsync(draft, ct) ?? NotSaved, ct);
        }
    }

    [HttpPost("{voteId:guid}/Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid voteId, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var result = await voteService.DeleteDraftAsync(voteId, actor.Id, ct);
        return result switch
        {
            AssemblyVoteActionResult.Ok => Success("Draft deleted.", nameof(Index)),
            AssemblyVoteActionResult.NotFound => NotFound(),
            AssemblyVoteActionResult.WrongState => Error("Only a draft can be deleted.", nameof(Index)),
            _ => Error("That delete was rejected.", nameof(Index))
        };
    }

    [HttpPost("{voteId:guid}/Open")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> Open(Guid voteId, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var (result, earlierItem) = await voteService.OpenAsync(voteId, actor.Id, ct);
        return result switch
        {
            AssemblyVoteActionResult.Ok => Success("Vote opened.", nameof(Index)),
            AssemblyVoteActionResult.NotFound => NotFound(),
            _ => Error(OpenRefusal(result, earlierItem), nameof(Index))
        };
    }

    /// <summary>Why <see cref="IAssemblyVoteService.OpenAsync"/> refused; the assembly page's Open voting shows the same text.</summary>
    internal static string OpenRefusal(AssemblyVoteActionResult result, string? earlierItem) => result switch
    {
        AssemblyVoteActionResult.WrongState => "Only a draft can be opened.",
        AssemblyVoteActionResult.ChainLocked => ChainLockedMessage,
        AssemblyVoteActionResult.ChainOrderUnclear =>
            "A ranked item needs its own agenda order before it opens: blank, or the same as another ranked item of this assembly, leaves the election order unclear.",
        AssemblyVoteActionResult.ChainWaiting =>
            $"Open the earlier ranked item “{earlierItem}” first: this item's election follows it.",
        AssemblyVoteActionResult.CandidateUnderTwoKeys =>
            "One linked member stands under two different keys in this assembly's ranked items. The count treats the same key as the same person, so give them one key everywhere.",
        AssemblyVoteActionResult.KeyForTwoCandidates =>
            "One key is linked to two different members in this assembly's ranked items. The count treats the same key as the same person, so give each member their own key.",
        _ => "That draft could not be opened. An election needs at least two candidates, the closing time must be in the future, and the electorate cannot be empty."
    };

    [HttpPost("{voteId:guid}/Stop")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> Stop(Guid voteId, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var result = await voteService.StopAsync(voteId, actor.Id, ct);
        return result switch
        {
            AssemblyVoteActionResult.Ok => Success("Vote closed.", nameof(Index)),
            AssemblyVoteActionResult.NotFound => NotFound(),
            AssemblyVoteActionResult.WrongState => Error("Only an open vote can be stopped.", nameof(Index)),
            _ => Error("That vote could not be stopped.", nameof(Index))
        };
    }

    [HttpPost("{voteId:guid}/Extend")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> Extend(Guid voteId, AssemblyVoteExtendFormModel model, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var result = await voteService.ExtendAsync(voteId, model.ToInstant(orgTimeZone.Zone), actor.Id, ct);
        return result switch
        {
            AssemblyVoteActionResult.Ok => Success("Closing time extended.", nameof(Index)),
            AssemblyVoteActionResult.NotFound => NotFound(),
            AssemblyVoteActionResult.WrongState => Error("Only an open vote can be extended.", nameof(Index)),
            _ => Error("The new closing time must be later than the current one.", nameof(Index))
        };
    }

    [HttpPost("{voteId:guid}/Cancel")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> Cancel(Guid voteId, AssemblyVoteCancelFormModel model, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        if (string.IsNullOrWhiteSpace(model.Reason))
            return Error("A cancellation reason is required.", nameof(Index));

        var result = await voteService.CancelAsync(voteId, model.Reason, actor.Id, ct);
        return result switch
        {
            AssemblyVoteActionResult.Ok => Success("Vote cancelled.", nameof(Index)),
            AssemblyVoteActionResult.NotFound => NotFound(),
            AssemblyVoteActionResult.WrongState => Error("Only an open vote can be cancelled.", nameof(Index)),
            _ => Error("A cancellation reason is required.", nameof(Index))
        };
    }

    /// <summary>Live tally for an Admin making a call at the assembly. Every call is audited by the service, choice content included.</summary>
    [HttpGet("{voteId:guid}/Peek")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> Peek(Guid voteId, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var (result, elections, recorded) = await voteService.PeekAsync(voteId, actor.Id, ct);
        if (result is null) return NotFound();

        // The vote closed before the click landed (or the admin typed the URL). Nothing was
        // logged, so the ordinary results page is both the honest destination and the one
        // that already shows this tally.
        if (!recorded)
        {
            return RedirectToAction(
                "Results", "GovernanceVotes", new { voteId });
        }

        // The member read supplies the option labels; it carries no tally of its own, so it
        // discloses nothing beyond the peek.
        var vote = await voteService.GetVoteForMemberAsync(voteId, actor.Id, ct);

        return View("~/Views/Governance/Votes/Admin/Peek.cshtml", new AssemblyVotePeekViewModel
        {
            VoteId = voteId,
            Result = result,
            Elections = elections,
            Options = vote?.Options ?? []
        });
    }

    [HttpGet("{voteId:guid}/Ballots")]
    public async Task<IActionResult> Ballots(Guid voteId, CancellationToken ct)
    {
        var actor = await GetCurrentUserInfoAsync(ct);
        if (actor is null) return Challenge();

        var ballots = await voteService.GetBallotsForBoardAsync(voteId, actor.Id, ct);
        if (ballots is null) return NotFound();

        // Ballots store option keys; the member-facing read supplies the labels.
        var vote = await voteService.GetVoteForMemberAsync(voteId, actor.Id, ct);

        return View("~/Views/Governance/Votes/Admin/Ballots.cshtml", new AssemblyVoteBallotsViewModel
        {
            VoteId = voteId,
            Ballots = ballots,
            Options = vote?.Options ?? []
        });
    }

    private const string ChainLockedMessage =
        "A ranked item cannot come before a ranked item of this assembly that has already opened or closed: "
        + "its result would change. Give this item a later agenda order.";

    /// <summary>The draft forms' second submit button: save, then fill the empty cultures.</summary>
    private const string TranslateAction = "save-translate";

    private static bool IsTranslate(string? submitAction) =>
        string.Equals(submitAction, TranslateAction, StringComparison.Ordinal);

    /// <summary>
    /// Machine-fills the cultures the author left blank from the vote's official culture, and
    /// flashes what happened. Never throws: the draft is already saved by the time it runs.
    /// </summary>
    private async Task TranslateAsync(Guid voteId, Guid actorId, string saved, CancellationToken ct)
    {
        try
        {
            var filled = await voteService.PreFillTranslationsAsync(
                voteId, CultureCatalog.SupportedCultureCodes, actorId, ct);
            SetSuccess(filled > 0
                ? $"{saved}; {filled} missing translation(s) pre-filled from the official culture — review them before opening."
                : $"{saved} — no missing translations to fill.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Assembly vote {VoteId}: translation pre-fill failed", voteId);
            SetError($"{saved}, but translation failed: {ex.Message}");
        }
    }

    private IActionResult Success(string message, string action)
    {
        SetSuccess(message);
        return RedirectToAction(action);
    }

    private IActionResult Error(string message, string action)
    {
        SetError(message);
        return RedirectToAction(action);
    }

    private Task<IActionResult> RedisplayEditAsync(
        Guid voteId, AssemblyVoteDraftFormViewModel model, string message, CancellationToken ct)
    {
        SetError(message);
        model.VoteId = voteId;
        return FormAsync(EditView, model, ct);
    }

    private const string NotSaved = "The draft was not saved.";

    /// <summary>Names every posted field the form could not read, with what was wrong with it.</summary>
    private string BindingProblem() =>
        "Not saved. " + string.Join(" ", ModelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .Select(entry => $"{entry.Key}: {entry.Value!.Errors[0].ErrorMessage}"));

    private const string CreateView = "~/Views/Governance/Votes/Admin/Create.cshtml";
    private const string EditView = "~/Views/Governance/Votes/Admin/Edit.cshtml";

    /// <summary>An election's title is its role, in every culture's own words.</summary>
    private void ApplyRole(AssemblyVoteDraftFormViewModel model)
    {
        if (model.ItemType != AgendaItemType.Election
            || !AssemblyVoteDraftFormViewModel.ElectionRoles.Any(r => string.Equals(r.Role, model.Role, StringComparison.Ordinal)))
            return;

        model.Title = CultureCatalog.SupportedCultureCodes.ToDictionary(
            culture => culture, culture => RoleTitle(model.Role!, culture), StringComparer.OrdinalIgnoreCase);
    }

    private string RoleTitle(string role, string culture)
    {
        using var scope = new CultureScope(culture);
        return localizer[$"Governance_Position_{role}"].Value;
    }

    private async Task<IActionResult> FormAsync(string view, AssemblyVoteDraftFormViewModel model, CancellationToken ct)
    {
        if (model.ItemType == AgendaItemType.Election && model.Role is null
            && model.Title.TryGetValue("en", out var english))
        {
            model.Role = AssemblyVoteDraftFormViewModel.ElectionRoles
                .Select(r => r.Role)
                .FirstOrDefault(role => string.Equals(RoleTitle(role, "en"), english, StringComparison.Ordinal));
        }

        model.Assemblies = [.. (await voteService.GetAssembliesAsync(ct)).OrderByDescending(a => a.StartsAt)];
        if (model.GeneralAssemblyId is { } assemblyId
            && await voteService.GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin: true, ct) is { } agenda)
        {
            model.OtherAgendaItems = [.. agenda.Items.Where(i => i.VoteId != model.VoteId)];
        }
        return View(view, model);
    }

    /// <summary>An agenda item goes back to its assembly's page, where it was added from.</summary>
    private IActionResult BackToList(AssemblyVoteDraftFormViewModel model) =>
        model.GeneralAssemblyId is { } assemblyId
            ? RedirectToAction("Edit", "GovernanceAssemblyAdmin", new { assemblyId })
            : RedirectToAction(nameof(Index));
}
