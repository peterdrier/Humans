using Humans.Base.Extensions;
using Humans.Base.Interfaces;
using Humans.Base.Controllers;
using Humans.Finance.Contracts;
using Humans.Preapprovals.Authorization;
using Humans.Preapprovals.Models;
using Humans.Preapprovals.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Preapprovals.Controllers;

/// <summary>
/// Localization-exempt. The policy admits any program manager; per-program operations are checked against the program
/// resource.
/// </summary>
[Authorize(Policy = PreapprovalsPolicies.Manage)]
[Route("Preapprovals/Admin")]
internal sealed class PreapprovalsAdminController(
    IOrgTimeZone orgTimeZone,
    IPreapprovalManagement preapprovals,
    IUserService users,
    IFinanceService finance,
    IStringLocalizer<PreapprovalsResource> localizer,
    IAuthorizationService authorization,
    IClock clock,
    ILogger<PreapprovalsAdminController> logger) : HumansControllerBase(users)
{
    private LocalDate Today => clock.TodayIn(orgTimeZone.Zone);

    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var (error, _) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;

        var programs = new List<ProgramInfo>();
        foreach (var program in await preapprovals.GetProgramsAsync())
        {
            if ((await authorization.AuthorizeAsync(User, program, ProgramOperationRequirement.View)).Succeeded)
                programs.Add(program);
        }
        return View(new AdminIndexViewModel
        {
            Today = Today,
            Programs = programs.OrderBy(p => p.Status).ThenBy(p => p.ClaimBy).ToList(),
            CanAdminister = (await authorization.AuthorizeAsync(User, FinancePolicies.Manage)).Succeeded
        });
    }

    [HttpGet("New")]
    [Authorize(Policy = FinancePolicies.Manage)]
    public async Task<IActionResult> New()
    {
        return View("Form", await FillAsync(new ProgramFormViewModel { ClaimBy = Today.PlusMonths(6) }));
    }

    [HttpPost("New")]
    [Authorize(Policy = FinancePolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> New(ProgramFormViewModel model)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        if (!ModelState.IsValid) return View("Form", await FillAsync(model));

        var result = await preapprovals.CreateProgramAsync(model.ToSave(), user.Id);
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Preapprovals admin New: rule {Rule}", refusal.Key);
            ModelState.AddModelError(string.Empty, localizer[refusal.Key, refusal.Args]);
            return View("Form", await FillAsync(model));
        }
        SetSuccess("Program created");
        return RedirectToAction(nameof(Program), new { programId = result.Value });
    }

    [HttpGet("{programId:guid}")]
    public async Task<IActionResult> Program(Guid programId)
    {
        var (program, forbidden) = await AuthorizedAsync(programId, ProgramOperationRequirement.View);
        if (forbidden is not null) return forbidden;

        return View(new AdminProgramViewModel
        {
            Program = program!,
            Today = Today,
            CanAdminister = (await authorization.AuthorizeAsync(User, program, ProgramOperationRequirement.Administer)).Succeeded,
            CanManage = (await authorization.AuthorizeAsync(User, program, ProgramOperationRequirement.Manage)).Succeeded,
        });
    }

    [HttpGet("{programId:guid}/Edit")]
    public async Task<IActionResult> Edit(Guid programId)
    {
        var (program, forbidden) = await AuthorizedAsync(programId, ProgramOperationRequirement.Administer);
        if (forbidden is not null) return forbidden;
        return View("Form", await FillAsync(ProgramFormViewModel.From(program!)));
    }

    [HttpPost("{programId:guid}/Edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Guid programId, ProgramFormViewModel model)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        var (program, forbidden) = await AuthorizedAsync(programId, ProgramOperationRequirement.Administer);
        if (forbidden is not null) return forbidden;
        model.Id = programId;
        model.KindLocked = program!.KindLocked;
        if (!ModelState.IsValid) return View("Form", await FillAsync(model));

        var result = await preapprovals.UpdateProgramAsync(programId, model.ToSave(), user.Id);
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Preapprovals admin Edit: rule {Rule}", refusal.Key);
            ModelState.AddModelError(string.Empty, localizer[refusal.Key, refusal.Args]);
            return View("Form", await FillAsync(model));
        }
        SetSuccess("Program saved");
        return RedirectToAction(nameof(Program), new { programId });
    }

    [HttpPost("{programId:guid}/Issue")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Issue(Guid programId, Guid? userId, decimal? amount, string? label) =>
        ManageAsync(programId, actor => userId is { } id
                ? preapprovals.IssueAsync(programId, id, amount, label, actor)
                : Task.FromResult(new PreapprovalMutationResult<Guid>(Refusal: new PreapprovalRefusal(PreapprovalErrorKeys.NoBeneficiaries))),
            "Pre-approval issued");

    [HttpPost("{programId:guid}/IssueMany")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> IssueMany(Guid programId, Guid[] userIds) =>
        ManageAsync(programId, actor => preapprovals.IssueManyAsync(programId, userIds, actor),
            "Pre-approvals issued");

    [HttpPost("{programId:guid}/Grants/{grantId:guid}/Approve")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Approve(Guid programId, Guid grantId, decimal? amount) =>
        ManageAsync(programId, actor => preapprovals.ApproveAsync(programId, grantId, amount, actor), "Application approved", grantId);

    [HttpPost("{programId:guid}/Grants/{grantId:guid}/Decline")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Decline(Guid programId, Guid grantId, string? note) =>
        ManageAsync(programId, actor => preapprovals.DeclineAsync(programId, grantId, note, actor), "Application declined", grantId);

    [HttpPost("{programId:guid}/Grants/{grantId:guid}/Revoke")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Revoke(Guid programId, Guid grantId, string? reason) =>
        ManageAsync(programId, actor => preapprovals.RevokeAsync(programId, grantId, reason, actor), "Pre-approval revoked", grantId);

    [HttpPost("{programId:guid}/Grants/{grantId:guid}/Amount")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Amount(Guid programId, Guid grantId, decimal amount) =>
        ManageAsync(programId, actor => preapprovals.ChangeAmountAsync(programId, grantId, amount, actor), "Amount changed", grantId);

    /// <summary>Loads the program and checks the operation against it; 404 and 403 as results.</summary>
    private async Task<(ProgramInfo? Program, IActionResult? Error)> AuthorizedAsync(
        Guid programId, ProgramOperationRequirement requirement)
    {
        var program = await preapprovals.GetProgramAsync(programId);
        if (program is null) return (null, NotFound());
        var allowed = await authorization.AuthorizeAsync(User, program, requirement);
        return allowed.Succeeded ? (program, null) : (null, Forbid());
    }

    /// <summary>A grant of another program is 404, so a manager of A never acts on B's grants.</summary>
    private async Task<IActionResult> ManageAsync(
        Guid programId, Func<Guid, Task<PreapprovalMutationResult>> act, string success,
         Guid? grantId = null)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        var (program, forbidden) = await AuthorizedAsync(programId, ProgramOperationRequirement.Manage);
        if (forbidden is not null) return forbidden;
        if (grantId is { } id && program!.Grants.All(g => g.Id != id)) return NotFound();
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed grant action on {ProgramId} by {UserId}", programId, user.Id);
            return BadRequest(ModelState);
        }

        var result = await act(user.Id);
        if (result.Refusal is { Key: PreapprovalErrorKeys.NotFound }) return NotFound();
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Preapprovals admin action on {ProgramId}: rule {Rule}", programId, refusal.Key);
            SetError(localizer[refusal.Key, refusal.Args]);
        }
        else
        {
            SetSuccess(success);
        }
        return RedirectToAction(nameof(Program), new { programId });
    }

    private async Task<IActionResult> ManageAsync<T>(
        Guid programId, Func<Guid, Task<PreapprovalMutationResult<T>>> act, string success) =>
        await ManageAsync(programId, async actor => (PreapprovalMutationResult)await act(actor), success);

    private async Task<ProgramFormViewModel> FillAsync(ProgramFormViewModel model)
    {
        model.Accounts = await finance.ListExpenseAccountsAsync(activeOnly: true);
        return model;
    }
}
