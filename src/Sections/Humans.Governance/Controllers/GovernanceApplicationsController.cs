using Humans.Base.Extensions;
using Humans.Governance.Domain;
using Humans.Base.Attributes;
using Humans.Base.Models.Tables;
using Humans.Governance.Services;
using Humans.Base.Controllers;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Humans.Governance.Contracts;
using Humans.Base.Authorization;
using Humans.Governance.Models;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Governance.Controllers;

[Authorize]
[Route("Governance/Applications")]
[AllowBeforeActiveMembership]
internal sealed class GovernanceApplicationsController(
    ApplicationDecisionService applicationDecisionService,
    IGovernanceService membershipTiers,
    IUserService userService,
    IStringLocalizer<GovernanceResource> localizer,
    ILogger<GovernanceApplicationsController> logger,
    IClock clock) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var applications = await applicationDecisionService.GetUserApplicationsAsync(CurrentUserId);

        var isApprovedColaborador = await membershipTiers.HasActiveApprovedTierAsync(
            CurrentUserId, MembershipTier.Colaborador, clock.GetCurrentInstant().InUtc().Date);

        var viewModel = new ApplicationIndexViewModel
        {
            Applications = [.. applications.OrderByDescending(a => a.SubmittedAt)],
            CanSubmitNew = !applications.Any(a => a.Status == ApplicationStatus.Submitted),
            IsApprovedColaborador = isApprovedColaborador,
        };

        return View("~/Views/Governance/Applications/Index.cshtml", viewModel);
    }

    [HttpGet("Create")]
    public async Task<IActionResult> Create()
    {
        var applications = await applicationDecisionService.GetUserApplicationsAsync(CurrentUserId);
        var hasPending = applications.Any(a => a.Status == ApplicationStatus.Submitted);

        if (hasPending)
        {
            SetError(localizer["Governance_Application_AlreadyPending"].Value);
            return RedirectToAction(nameof(Index));
        }

        // Radio default only: Submit accepts either tier.
        var isApprovedColaborador = await membershipTiers.HasActiveApprovedTierAsync(
            CurrentUserId, MembershipTier.Colaborador, clock.GetCurrentInstant().InUtc().Date);

        return View("~/Views/Governance/Applications/Create.cshtml", new ApplicationCreateViewModel
        {
            MembershipTier = isApprovedColaborador ? MembershipTier.Asociado : MembershipTier.Colaborador,
        });
    }

    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ApplicationCreateViewModel model)
    {
        if (!model.ConfirmAccuracy)
        {
            ModelState.AddModelError(nameof(model.ConfirmAccuracy), localizer["Governance_Application_ConfirmAccuracy"].Value);
        }

        if (!ModelState.IsValid)
        {
            return View("~/Views/Governance/Applications/Create.cshtml", model);
        }

        try
        {
            var result = await applicationDecisionService.SubmitAsync(
                CurrentUserId, model.MembershipTier, model.Motivation ?? string.Empty,
                model.AdditionalInfo, model.SignificantContribution, model.RoleUnderstanding,
                model.AsociadoCriteria.Aggregate(AsociadoCriteria.None, (all, one) => all | one),
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

            if (!result.Success)
            {
                SetSubmissionError(result.ErrorKey);

                if (!ModelState.IsValid)
                    return View("~/Views/Governance/Applications/Create.cshtml", model);

                return RedirectToAction(nameof(Index));
            }

            SetSuccess(localizer["Governance_Application_Submitted"].Value);
            return RedirectToAction(nameof(Details), new { id = result.ApplicationId });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to submit application for user {UserId}", CurrentUserId);
            SetError(localizer["Governance_Application_SubmitError"].Value);
            return RedirectToAction(nameof(Index));
        }
    }

    private void SetSubmissionError(string? errorKey)
    {
        if (string.Equals(errorKey, "AlreadyPending", StringComparison.Ordinal))
        {
            SetError(localizer["Governance_Application_AlreadyPending"].Value);
            return;
        }

        (string? Field, string? ResourceKey) fieldError = errorKey switch
        {
            "InvalidTier" => (nameof(ApplicationCreateViewModel.MembershipTier), "Governance_Application_InvalidTier"),
            "MotivationRequired" => (nameof(ApplicationCreateViewModel.Motivation), "Governance_Application_MotivationRequired"),
            "SignificantContributionRequired" => (nameof(ApplicationCreateViewModel.SignificantContribution), "Governance_Application_SignificantContributionRequired"),
            "RoleUnderstandingRequired" => (nameof(ApplicationCreateViewModel.RoleUnderstanding), "Governance_Application_RoleUnderstandingRequired"),
            "AsociadoCriteriaRequired" => (nameof(ApplicationCreateViewModel.AsociadoCriteria), "Governance_Application_AsociadoCriteriaRequired"),
            "MotivationLength" => (nameof(ApplicationCreateViewModel.Motivation), "Governance_Application_MotivationLength"),
            "AdditionalInfoTooLong" => (nameof(ApplicationCreateViewModel.AdditionalInfo), "Governance_Application_AdditionalInfoTooLong"),
            "SignificantContributionTooLong" => (nameof(ApplicationCreateViewModel.SignificantContribution), "Governance_Application_SignificantContributionTooLong"),
            "RoleUnderstandingTooLong" => (nameof(ApplicationCreateViewModel.RoleUnderstanding), "Governance_Application_RoleUnderstandingTooLong"),
            _ => (null, null),
        };
        if (fieldError.Field is not null)
            ModelState.AddModelError(fieldError.Field, localizer[fieldError.ResourceKey!].Value);
    }

    [HttpGet("Details/{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        var application = await applicationDecisionService.GetUserApplicationDetailAsync(id, CurrentUserId);
        if (application is null)
            return NotFound();

        var viewModel = new ApplicationDetailViewModel
        {
            Id = application.Id,
            Status = application.Status,
            Motivation = application.Motivation,
            AdditionalInfo = application.AdditionalInfo,
            SignificantContribution = application.SignificantContribution,
            RoleUnderstanding = application.RoleUnderstanding,
            AsociadoCriteria = application.AsociadoCriteria,
            MembershipTier = application.MembershipTier,
            SubmittedAt = application.SubmittedAt,
            ResolvedAt = application.ResolvedAt,
            ReviewedByUserId = application.ReviewedByUserId,
            DecisionNote = application.DecisionNote,
            CanWithdraw = application.CanWithdraw,
            History = [.. application.History.OrderByDescending(h => h.ChangedAt)],
        };

        return View("~/Views/Governance/Applications/Details.cshtml", viewModel);
    }

    [HttpPost("Withdraw/{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Withdraw(Guid id)
    {
        try
        {
            var result = await applicationDecisionService.WithdrawAsync(id, CurrentUserId);

            if (!result.Success)
            {
                if (string.Equals(result.ErrorKey, "CannotWithdraw", StringComparison.Ordinal))
                    SetError(localizer["Governance_Application_CannotWithdraw"].Value);
                return RedirectToAction(nameof(Details), new { id });
            }

            SetSuccess(localizer["Governance_Application_Withdrawn"].Value);
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to withdraw application {ApplicationId}", id);
            SetError(localizer["Governance_Application_CannotWithdraw"].Value);
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    [HttpGet("Admin")]
    [Authorize(Policy = PolicyNames.BoardOrAdmin)]
    public async Task<IActionResult> Admin(string? status, string? tier, Guid? userId, int page = 1)
    {
        var pageSize = 20;
        var (items, totalCount) = await applicationDecisionService.GetFilteredApplicationsAsync(
            status, tier, userId, page, pageSize);

        var applications = items.Select(a => new AdminApplicationViewModel
        {
            Id = a.Id,
            UserId = a.UserId,
            UserEmail = a.UserEmail,
            Status = a.Status,
            StatusBadgeClass = EnumBadgeMap.For(a.Status),
            SubmittedAt = a.SubmittedAt,
            MotivationPreview = a.Motivation.Truncate(103, "..."),
            MembershipTier = a.MembershipTier,
        }).ToList();

        var viewModel = new AdminApplicationListViewModel
        {
            Applications = applications,
            StatusFilter = status,
            TierFilter = tier,
            UserIdFilter = userId,
            TotalCount = totalCount,
            PageNumber = page,
            PageSize = pageSize,
        };

        return View("~/Views/Governance/Applications/Admin.cshtml", viewModel);
    }

    [HttpGet("Admin/{id:guid}")]
    [Authorize(Policy = PolicyNames.BoardOrAdmin)]
    public async Task<IActionResult> AdminDetail(Guid id)
    {
        var application = await applicationDecisionService.GetApplicationDetailAsync(id);

        if (application is null)
        {
            return NotFound();
        }

        var viewModel = new AdminApplicationDetailViewModel
        {
            Id = application.Id,
            UserId = application.UserId,
            UserEmail = application.UserEmail,
            Status = application.Status,
            Motivation = application.Motivation,
            AdditionalInfo = application.AdditionalInfo,
            SignificantContribution = application.SignificantContribution,
            RoleUnderstanding = application.RoleUnderstanding,
            AsociadoCriteria = application.AsociadoCriteria,
            MembershipTier = application.MembershipTier,
            Language = application.Language,
            SubmittedAt = application.SubmittedAt,
            ReviewedByUserId = application.ReviewedByUserId,
            DecisionNote = application.DecisionNote,
            CanApproveReject = application.CanApproveReject,
            History = [.. application.History.OrderByDescending(h => h.ChangedAt)],
        };

        return View("~/Views/Governance/Applications/AdminDetail.cshtml", viewModel);
    }
}
