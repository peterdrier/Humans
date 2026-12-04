using Humans.Base.Extensions;
using Humans.Users.Models;
using Microsoft.AspNetCore.Hosting;
// @e2e: board.spec.ts
// @e2e: profile.spec.ts
using Humans.Consent.Contracts;
using Humans.Google.Contracts;
using Humans.Onboarding.Contracts;
using Humans.Users.Contracts;
using Humans.Base.Controllers;
using Humans.Base;
using Humans.Base.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Humans.Users.Services;

namespace Humans.Users.Controllers;

[Authorize(Policy = UsersPolicies.Read)]
[Route("Users/Admin")]
internal sealed class UsersAdminController(
    IUserManagement userService,
    IUserEmailService userEmailService,
    IConsentService consentService,
    IHumanLifecycleService humanLifecycleService,
    IOnboardingIntake onboardingService,
    IUsersAudienceService audienceService,
    IAccountDeletionService accountDeletionService,
    IGoogleService googleIdentities,
    IWebHostEnvironment environment,
    ILogger<UsersAdminController> logger,
    IStringLocalizer<SharedResource> localizer) : HumansControllerBase(userService)
{
    private readonly IUserManagement _userService = userService;

    [HttpGet("")]
    public async Task<IActionResult> AdminList(
        string? search,
        string? filter,
        string sort = "name",
        string dir = "asc",
        int page = 1,
        CancellationToken ct = default)
    {
        search = search?.Trim();
        var allUsers = await _userService.GetAllRawUserInfosAsync(ct).ConfigureAwait(false);
        var allUserIds = allUsers.Select(u => u.Id).ToList();
        var notificationEmails =
            await userEmailService.GetNotificationEmailsByUserIdsAsync(allUserIds, ct);

        IReadOnlySet<Guid>? searchUserIds = null;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var searchResults = await _userService.SearchUsersAsync(
                search, PersonSearchFields.AdminAll, limit: int.MaxValue, ct);

            var byEmail = allUsers
                .Where(u =>
                    (u.Email ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    u.BurnerName.Contains(search, StringComparison.OrdinalIgnoreCase))
                .Select(u => u.Id);

            searchUserIds = searchResults
                .Select(r => r.UserId)
                .Concat(byEmail)
                .ToHashSet();
        }

        // Google's verdicts, loaded only when the Google-rejected filter asks.
        IReadOnlySet<Guid>? googleRejectedUserIds = null;
        if (string.Equals(filter, AdminHumanListAssembler.GoogleRejectedFilter, StringComparison.OrdinalIgnoreCase))
        {
            googleRejectedUserIds = (await googleIdentities.GetWorkspaceIdentitiesAsync(allUserIds, ct))
                .Where(kv => kv.Value.Status == GoogleEmailStatus.Rejected)
                .Select(kv => kv.Key)
                .ToHashSet();
        }

        var allRows = AdminHumanListAssembler.Assemble(
            allUsers,
            notificationEmails,
            searchUserIds,
            filter,
            googleRejectedUserIds);

        var viewModel = AdminHumanListViewModelBuilder.Build(
            allRows,
            search,
            filter,
            sort,
            dir,
            page);

        return View(viewModel);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> AdminDetail(Guid id, CancellationToken ct)
    {
        var info = await _userService.GetRawUserInfoAsync(id, ct);
        if (info is null)
            return NotFound();

        var userEmails = await userEmailService.GetEntitiesByUserIdAsync(id, ct);
        var consentCount = await consentService.GetConsentRecordCountAsync(id, ct);

        var viewModel = AdminHumanDetailViewModelBuilder.Build(
            info,
            userEmails,
            consentCount);

        return View(viewModel);
    }

    [HttpPost("{id:guid}/Suspend")]
    [Authorize(Policy = UsersPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SuspendHuman(Guid id, string? notes)
    {
        var currentUser = await GetCurrentUserInfoAsync(HttpContext.RequestAborted);
        if (currentUser is null)
            return NotFound();

        var result = await humanLifecycleService.SuspendAsync(id, currentUser.Id, notes);
        if (!result.Success)
            return NotFound();

        SetSuccess(localizer["Admin_MemberSuspended"].Value);
        return RedirectToAction(nameof(AdminDetail), new { id });
    }

    [HttpPost("{id:guid}/Unsuspend")]
    [Authorize(Policy = UsersPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnsuspendHuman(Guid id)
    {
        var currentUser = await GetCurrentUserInfoAsync(HttpContext.RequestAborted);
        if (currentUser is null)
            return NotFound();

        var result = await humanLifecycleService.UnsuspendAsync(id, currentUser.Id);
        if (!result.Success)
            return NotFound();

        SetSuccess(localizer["Admin_MemberUnsuspended"].Value);
        return RedirectToAction(nameof(AdminDetail), new { id });
    }

    [HttpPost("{id:guid}/Reject")]
    [Authorize(Policy = UsersPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectSignup(Guid id, string? reason)
    {
        var currentUser = await GetCurrentUserInfoAsync(HttpContext.RequestAborted);
        if (currentUser is null)
            return Unauthorized();

        var result = await onboardingService.RejectSignupAsync(id, currentUser.Id, reason);
        if (!result.Success)
        {
            if (string.Equals(result.ErrorKey, "ReviewTextTooLong", StringComparison.Ordinal))
            {
                SetError("Rejection reason must be 4,000 characters or fewer.");
                return RedirectToAction(nameof(AdminDetail), new { id });
            }

            if (!string.Equals(result.ErrorKey, "AlreadyRejected", StringComparison.Ordinal))
                return NotFound();

            SetError("This human has already been rejected.");
            return RedirectToAction(nameof(AdminDetail), new { id });
        }

        SetSuccess("Signup rejected.");
        return RedirectToAction(nameof(AdminDetail), new { id });
    }

    // Stricter than the class-level Board-or-Admin gate.
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [HttpGet("Audience")]
    public async Task<IActionResult> Audience(int? year, CancellationToken ct)
    {
        try
        {
            var segmentation = await audienceService.GetAudienceSegmentationAsync(year, ct);

            var model = new AudienceSegmentationViewModel
            {
                TotalAccounts = segmentation.TotalAccounts,
                WithTicket = segmentation.WithTicket,
                WithProfile = segmentation.WithProfile,
                WithBoth = segmentation.WithBoth,
                WithNeither = segmentation.WithNeither,
                AvailableYears = segmentation.AvailableYears.OrderByDescending(availableYear => availableYear).ToList(),
                SelectedYear = segmentation.SelectedYear,
            };

            return View(model);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Error loading audience segmentation data");
            SetError("Failed to load audience segmentation data.");
            return RedirectToAction("Index", "Admin");
        }
    }

    // For a person who asked by email; it starts their own request, with the same grace period and cancel.
    [HttpPost("{id:guid}/RequestDeletion")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestDeletionOnBehalf(Guid id)
    {
        var currentUser = await GetCurrentUserInfoAsync(HttpContext.RequestAborted);
        if (currentUser is null)
            return Unauthorized();

        var result = await accountDeletionService.RequestDeletionAsync(id, currentUser.Id);
        if (string.Equals(result.ErrorKey, "AlreadyPending", StringComparison.Ordinal))
        {
            SetError("A deletion is already pending for this human.");
            return RedirectToAction(nameof(AdminDetail), new { id });
        }

        if (!result.Success)
            return NotFound();

        SetSuccess($"Deletion requested. It runs on {result.EffectiveDeletionDate?.ToDateTimeUtc().ToDate()} unless they cancel.");
        return RedirectToAction(nameof(AdminDetail), new { id });
    }

    // Dev/QA only.
    [HttpPost("{id:guid}/Purge")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PurgeHuman(Guid id)
    {
        // Before the purge collapses the identity.
        var displayName = (await _userService.GetRawUserInfoAsync(id, HttpContext.RequestAborted))?.BurnerName;
        var currentUser = await GetCurrentUserInfoAsync(HttpContext.RequestAborted);

        // AccountDeletionService.PurgeAsync owns the production and self-purge refusals.
        var result = await accountDeletionService.PurgeAsync(id, currentUser?.Id);
        if (string.Equals(result.ErrorKey, AccountDeletionService.PurgeRefusedSelf, StringComparison.Ordinal))
        {
            SetError("You cannot purge your own account.");
            return RedirectToAction(nameof(AdminDetail), new { id });
        }

        if (!result.Success)
            return NotFound();

        logger.LogWarning(
            "Admin {AdminId} purged human {HumanId} ({DisplayName}) in {Environment}",
            currentUser?.Id, id, displayName, environment.EnvironmentName);

        SetSuccess($"Purged {displayName}. They will get a fresh account on next login.");
        return RedirectToAction(nameof(AdminList));
    }

}
