using Microsoft.AspNetCore.Mvc.ModelBinding;
using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Users.Contracts;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Models;
using Humans.Workgroups.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Workgroups.Controllers;

[Authorize(Policy = PolicyNames.BoardOrAdmin)]
[Route("Workgroups/Admin")]
internal sealed class WorkgroupsAdminController(
    IWorkgroupService workgroups,
    IUserService users,
    IStringLocalizer<WorkgroupsResource> localizer,
    IClock clock,
    ILogger<WorkgroupsAdminController> logger) : HumansControllerBase(users)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var register = await workgroups.GetRegisterAsync();
        return View(nameof(Index), new AdminQueueViewModel
        {
            Now = clock.GetCurrentInstant(),
            Register = register,
            RootDriveFolderId = await workgroups.GetRootDriveFolderIdAsync()
        });
    }

    [HttpPost("{id:guid}/Register")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Register(Guid id) =>
        ActAsync(actor => workgroups.RegisterAsync(id, actor), "Registered");

    [HttpPost("{id:guid}/Refer")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Refer(Guid id, string? note, string? slug) =>
        ActAsync(actor => workgroups.ReferAsync(id, actor, note), "Referred to the Board", id, slug, note);

    [HttpPost("{id:guid}/Refuse")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Refuse(Guid id, string? reasons, string? slug) =>
        ActAsync(actor => workgroups.RefuseAsync(id, actor, reasons ?? string.Empty), "Registration refused", id, slug, reasons);

    [HttpPost("{id:guid}/Withdraw")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Withdraw(Guid id, string? reasons, string? slug) =>
        ActAsync(actor => workgroups.WithdrawAsync(id, actor, reasons ?? string.Empty), "Registration withdrawn", id, slug, reasons);

    [HttpPost("{id:guid}/Close")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Close(Guid id, string? reasons, string? slug) =>
        ActAsync(actor => workgroups.CloseAsync(id, actor, reasons ?? string.Empty), "Group closed", id, slug, reasons);

    [HttpPost("{id:guid}/Reactivate")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Reactivate(Guid id, string? slug) =>
        ActAsync(actor => workgroups.ReactivateAsync(id, actor), "Group reactivated", id, slug);

    /// <summary>The Board's override of the member-run handover; a coordinatorless group needs it.</summary>
    [HttpPost("{id:guid}/Coordinators")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Coordinators(Guid id, Guid?[] coordinatorUserIds, string? slug) =>
        ActAsync(actor => workgroups.AppointCoordinatorsAsync(id, actor, coordinatorUserIds.OfType<Guid>().ToArray()),
            "Coordinators set", id, slug);

    [HttpGet("RegisterExisting")]
    public Task<IActionResult> RegisterExisting() =>
        RegisterExistingViewAsync(new RegisterExistingViewModel
        {
            RegisteredOn = clock.GetCurrentInstant().InUtc().Date,
            Budget = new WorkgroupBudgetFormViewModel { AccountMode = "create" }
        });

    [HttpPost("RegisterExisting")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegisterExisting(RegisterExistingViewModel model)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid Workgroup registration form for user {UserId}", user.Id);
            return await RegisterExistingViewAsync(model);
        }

        // Midnight UTC is precise enough for a backdated start.
        var registeredAt = model.RegisteredOn.AtMidnight().InUtc().ToInstant();
        var result = await workgroups.RegisterExistingAsync(user.Id,
            new WorkgroupBootstrap(model.Application.ToApplication(), model.CoordinatorUserId, registeredAt,
                model.Budget.ToSave()));
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Workgroups admin RegisterExisting: rule {Rule}", refusal.Key);
            ModelState.AddModelError(string.Empty,
                refusal.IsOperatorMessage ? refusal.Key : localizer[refusal.Key, refusal.Args].Value);
            return await RegisterExistingViewAsync(model);
        }

        SetSuccess("Existing group registered");
        return RedirectToAction(nameof(Index));
    }

    // A group already booking to a differently named Holded account must be linkable here, or registering it
    // mints an orphan "Workgroups / {name}" account.
    private async Task<IActionResult> RegisterExistingViewAsync(RegisterExistingViewModel model)
    {
        model.ExpenseAccounts = await workgroups.ListExpenseAccountsAsync();
        return View(nameof(RegisterExisting), model);
    }

    [HttpPost("{id:guid}/Budget")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Budget(Guid id, WorkgroupBudgetFormViewModel model, string slug)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Workgroups admin Budget: rule InvalidForm");
            SetError("Check the budget amount and account.");
            return RedirectToAction("Details", "Workgroups", new { slug = id });
        }

        var result = await workgroups.SetBudgetAsync(id, user.Id, model.ToSave());
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Workgroups admin Budget: rule {Rule}", refusal.Key);
            SetError(refusal.IsOperatorMessage ? refusal.Key : localizer[refusal.Key, refusal.Args].Value);
        }
        else
        {
            var account = result.Value;
            SetSuccess(account switch
            {
                { Created: true } => $"Budget saved; created Holded account {account.AccountNum} '{account.Name}'.",
                { Created: false } => $"Budget saved; linked to existing Holded account {account.AccountNum} '{account.Name}'.",
                null => "Budget saved.",
            });
        }
        return RedirectToAction("Details", "Workgroups", new { slug = id });
    }

    [HttpPost("{id:guid}/GoogleGroup")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> GoogleGroup(Guid id, string? prefix, string? slug) =>
        ActAsync(actor => workgroups.SetGoogleGroupAsync(id, actor, prefix), "Email group saved", id, slug);

    [HttpPost("Documents/{id:guid}/Disposition")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Disposition(
        Guid id, [BindRequired] WorkgroupDisposition disposition, string? note) =>
        ActAsync(actor => workgroups.RecordDispositionAsync(id, actor, disposition, note ?? string.Empty),
            "Disposition recorded");

    [HttpGet("Settings")]
    public async Task<IActionResult> Settings() =>
        View(new WorkgroupsSettingsViewModel
        {
            RootDriveFolderId = await workgroups.GetRootDriveFolderIdAsync() ?? string.Empty
        });

    [HttpPost("Settings")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(WorkgroupsSettingsViewModel model)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        if (!ModelState.IsValid) return View(model);

        var result = await workgroups.SetRootDriveFolderIdAsync(model.RootDriveFolderId, user.Id);
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Workgroups root Drive folder rejected: rule {Rule}", refusal.Key);
            ModelState.AddModelError(nameof(model.RootDriveFolderId), localizer[refusal.Key, refusal.Args]);
            return View(model);
        }

        SetSuccess("Root Drive folder saved");
        return RedirectToAction(nameof(Index));
    }

    internal static string DraftKey(Guid? id, string action) => $"WorkgroupsDraft:{id}:{action}";

    /// <summary>Lands on the group's Details page when the form carries its slug, otherwise on the queue.</summary>
    private async Task<IActionResult> ActAsync<T>(
        Func<Guid, Task<T>> action, string success, Guid? id = null, string? slug = null, string? draft = null) where T : WorkgroupMutationResult
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed workgroup admin {Action} input for user {UserId}",
                ControllerContext.ActionDescriptor.ActionName, user.Id);
            return BadRequest(ModelState);
        }

        var result = await action(user.Id);
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Workgroups admin {Action}: rule {Rule}",
                ControllerContext.ActionDescriptor.ActionName, refusal.Key);
            SetError(localizer[refusal.Key, refusal.Args]);
            if (draft is { Length: <= 4000 }) TempData[DraftKey(id, ControllerContext.ActionDescriptor.ActionName)] = draft;
        }
        else
        {
            SetSuccess(success);
        }

        return string.IsNullOrEmpty(slug)
            ? RedirectToAction(nameof(Index))
            : RedirectToAction("Details", "Workgroups", new { slug = id });
    }

}
