using Humans.Base.Interfaces;
using Humans.Base.Controllers;
using Humans.Surveys.Authorization;
using Humans.Surveys.Contracts;
using Humans.Surveys.Services;
using Humans.Surveys.Services.WordingCheck;
using Humans.Teams.Contracts;
using Humans.Surveys.Domain;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Surveys.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using Microsoft.Extensions.Localization;
using NodaTime;
using Humans.Users.Contracts;

namespace Humans.Surveys.Controllers;

/// <summary>
/// Any Human with an approved profile may make a survey, for no group or for a work group they are in, and submit it;
/// Surveys Admin and Admin get the rest, and Board reads everything without changing it. A group's members run its
/// surveys and its coordinators read the results once closed; a no-group survey is its maker's. Access is enforced by
/// <see cref="SurveyAuthorizationHandler"/>, never by filtering in the view.
/// </summary>
[Authorize(Policy = PolicyNames.AppAccess)]
[Route("Survey/Admin")]
internal sealed class SurveyAdminController(
    IOrgTimeZone orgTimeZone,
    ISurveyService surveyService,
    ISurveyResults surveyResults,
    ISurveyInvitations invitations,
    ISurveyWordingCheck wordingCheck,
    ITeamService teamService,
    IUserService userService,
    IAuthorizationService authorizationService,
    IStringLocalizer<SurveysResource> localizer,
    ILogger<SurveyAdminController> logger) : HumansControllerBase(userService)
{
    private DateTimeZone OrgZone => orgTimeZone.Zone;

    private SurveyViewer CurrentViewer(Guid actorId) =>
        new(actorId, SurveysRoles.SeesEverySurvey(User), SurveysRoles.ManagesEverySurvey(User));

    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        if (GetCurrentUserId() is not { } userId) return Forbid();

        var viewer = CurrentViewer(userId);
        var summaries = await surveyService.GetAdminSummariesAsync(viewer);
        var ordered = summaries
            .OrderBy(s => s.Status)
            .ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return View(new SurveyAdminIndexViewModel
        {
            Surveys = ordered,
            SeesEverySurvey = viewer.SeesEverySurvey,
            ManagesEverySurvey = viewer.ManagesEverySurvey,
        });
    }

    [HttpGet("Queue")]
    [Authorize(Policy = SurveysPolicies.Read)]
    public async Task<IActionResult> Queue()
    {
        var items = await surveyService.GetPendingApprovalQueueAsync();
        return View(nameof(Queue), items.OrderBy(item => item.SubmittedAt).ToList());
    }

    [HttpPost("Approve/{id:guid}")]
    [Authorize(Policy = SurveysPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(Guid id, string? returnUrl)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        var viewer = CurrentViewer(actorId);
        var result = await surveyService.ApproveAsync(id, viewer);
        if (result.Succeeded)
        {
            var message = localizer["Surveys_Admin_Queue_Approved", result.Send!.EmailsQueued, result.Send.Failed];
            if (result.Send.Failed > 0) SetError(message);
            else SetSuccess(message);
        }
        else
        {
            logger.LogWarning("Survey approval rejected for {SurveyId}: {Reason}", id, result.Refusal);
            SetError(result.Refusal!);
        }
        return ReturnOrQueue(returnUrl);
    }

    [HttpPost("Reject/{id:guid}")]
    [Authorize(Policy = SurveysPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(Guid id, string note, string? returnUrl)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        var viewer = CurrentViewer(actorId);
        var result = await surveyService.RejectAsync(id, viewer, note);
        if (!result.Succeeded)
        {
            logger.LogWarning("Survey rejection rejected for {SurveyId}: {Reason}", id, result.Refusal);
            if (IsLocalReturnUrl(returnUrl))
            {
                SetError(result.Refusal!);
                return LocalRedirect(returnUrl);
            }
            ModelState.AddModelError(string.Empty, result.Refusal!);
            ViewData[$"RejectionNote:{id}"] = note;
            return await Queue();
        }
        SetSuccess(localizer["Surveys_Admin_Queue_Rejected"]);
        return ReturnOrQueue(returnUrl);
    }

    // The builder and Send pages post approve/reject too; send the reviewer back where they were.
    private IActionResult ReturnOrQueue(string? returnUrl) =>
        IsLocalReturnUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Queue));

    private bool IsLocalReturnUrl([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl);

    [HttpPost("Submit/{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(Guid id)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return NotFound();

        var auth = await authorizationService.AuthorizeAsync(User, detail, new SurveyOperationRequirement(SurveyOperation.Submit));
        if (!auth.Succeeded) return Forbid();

        var result = await surveyService.SubmitForApprovalAsync(id, actorId);
        if (result.Succeeded)
            SetSuccess(localizer["Surveys_Admin_Index_Submitted"]);
        else
        {
            logger.LogWarning("Survey submit-for-approval rejected for {SurveyId}: {Reason}", id, result.ErrorKey);
            SetError(localizer[result.ErrorKey ?? "Surveys_SubmitFailed"]);
        }
        // Index, not Edit: a successful submit leaves the survey PendingApproval, which the
        // authorization handler no longer lets an ordinary author edit.
        return RedirectToAction(nameof(Index));
    }

    // Every move out of Draft (Submit, Open) and out of the queue (Approve) goes through the wording check page. The
    // check is advice: the page's buttons post to the same actions as before and never wait for the check.
    [HttpGet("Check/{id:guid}")]
    public async Task<IActionResult> Check(Guid id)
    {
        var access = await RequireCheckAsync(id);
        if (access.Error is not null) return access.Error;
        return View(access.Model);
    }

    [HttpGet("Check/{id:guid}/Result")]
    public async Task<IActionResult> CheckResult(Guid id)
    {
        var access = await RequireCheckAsync(id);
        if (access.Error is not null) return access.Error;

        var result = await wordingCheck.RunAsync(access.Detail!, CultureInfo.CurrentUICulture.Name);
        // An Asociado vote's definition is frozen once it leaves Draft, so the save would refuse every rewrite.
        var definitionLocked = access.Detail!.Editable.IsAsociadoVote && access.Detail.Status != SurveyStatus.Draft;
        var canAccept = !definitionLocked && (await authorizationService.AuthorizeAsync(
            User, access.Detail, new SurveyOperationRequirement(SurveyOperation.Edit))).Succeeded;
        return PartialView("_WordingCheckResult", new SurveyWordingCheckResultViewModel
        {
            Id = id,
            Result = result,
            CanAccept = canAccept,
        });
    }

    [HttpPost("Check/{id:guid}/Accept")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptRewrite(Guid id, string target, string rewrite)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return NotFound();
        var auth = await authorizationService.AuthorizeAsync(User, detail, new SurveyOperationRequirement(SurveyOperation.Edit));
        if (!auth.Succeeded) return Forbid();

        var result = await wordingCheck.AcceptAsync(id, target, rewrite, CurrentViewer(actorId));
        if (result.Succeeded)
            SetSuccess(localizer["Surveys_Check_Accepted"]);
        else
        {
            logger.LogWarning("Wording check rewrite rejected for {SurveyId}: {Reason}", id, result.Error?.DiagnosticMessage);
            SetError(result.Error?.Key is { } key
                ? localizer[key, result.Error.Args].Value
                : localizer["Surveys_Validation_SaveFailed"].Value);
        }
        return RedirectToAction(nameof(Check), new { id });
    }

    /// <summary>
    /// The check runs only for someone who may make one of the moves it guards, so a reader who can only look (the
    /// Board) never starts a model call.
    /// </summary>
    private async Task<(IActionResult? Error, SurveyDetail? Detail, SurveyWordingCheckViewModel? Model)> RequireCheckAsync(Guid id)
    {
        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return (NotFound(), null, null);

        var manages = SurveysRoles.ManagesEverySurvey(User);
        var model = new SurveyWordingCheckViewModel
        {
            Id = id,
            Title = detail.Editable.Title.Resolve(detail.Editable.DefaultCulture, detail.Editable.DefaultCulture),
            IsAsociadoVote = detail.Editable.IsAsociadoVote,
            CanSubmit = (await authorizationService.AuthorizeAsync(
                User, detail, new SurveyOperationRequirement(SurveyOperation.Submit))).Succeeded,
            CanOpen = manages && detail.Status == SurveyStatus.Draft,
            CanApprove = manages && detail.Status == SurveyStatus.PendingApproval,
            CanTranslate = !(detail.Editable.IsAsociadoVote && detail.Status != SurveyStatus.Draft)
                && (await authorizationService.AuthorizeAsync(
                    User, detail, new SurveyOperationRequirement(SurveyOperation.Edit))).Succeeded,
        };
        return model.CanSubmit || model.CanOpen || model.CanApprove
            ? (null, detail, model)
            : (Forbid(), null, null);
    }

    [HttpGet("Official/{id:guid}")]
    [Authorize(Policy = SurveysPolicies.Read)]
    public async Task<IActionResult> Official(Guid id)
    {
        if (GetCurrentUserId() is not { } userId) return Forbid();

        var link = await surveyService.GetOfficialLinkAsync(id, userId);
        if (link?.InvitationToken is { } token)
        {
            return RedirectToAction(nameof(SurveyController.Answer), "Survey", new { t = token });
        }
        if (link?.PublicSlug is { } slug)
        {
            return RedirectToAction(nameof(SurveyController.Public), "Survey", new { slug });
        }

        SetError("No active survey link is available for you.");
        return RedirectToAction(nameof(Send), new { id });
    }

    /// <summary><paramref name="madeFor"/> prefills "Made for" from a work group's New survey button.</summary>
    [HttpGet("Create")]
    public async Task<IActionResult> Create(Guid? madeFor)
    {
        if (GetCurrentUserId() is not { } userId) return Forbid();

        var choices = await surveyService.GetMadeForChoicesAsync(userId, current: null);
        var vm = new SurveyBuilderViewModel
        {
            Teams = await LoadTeamsAsync(),
            ManagesEverySurvey = SurveysRoles.ManagesEverySurvey(User),
            MadeForChoices = choices,
            MadeForId = choices.Any(choice => choice.Id == madeFor) ? madeFor : null,
        };
        return View("Builder", vm);
    }

    [HttpGet("Edit/{id:guid}")]
    public async Task<IActionResult> Edit(Guid id)
    {
        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return NotFound();

        var auth = await authorizationService.AuthorizeAsync(User, detail, new SurveyOperationRequirement(SurveyOperation.Edit));
        if (!auth.Succeeded) return Forbid();

        if (GetCurrentUserId() is not { } userId) return Forbid();

        var vm = SurveyBuilderViewModel.FromDetail(detail, await LoadTeamsAsync(), OrgZone);
        vm.HasSavedAnswers = await surveyService.HasSavedAnswersAsync(id);
        vm.ManagesEverySurvey = SurveysRoles.ManagesEverySurvey(User);
        vm.MadeForChoices = await surveyService.GetMadeForChoicesAsync(userId, detail.Editable.MadeForId);
        vm.CanSubmit = (await authorizationService.AuthorizeAsync(
            User, detail, new SurveyOperationRequirement(SurveyOperation.Submit))).Succeeded;
        return View("Builder", vm);
    }

    private async Task<(IActionResult? Error, SurveyDetail? Detail)> RequirePreviewAsync(Guid id)
    {
        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return (NotFound(), null);
        var auth = await authorizationService.AuthorizeAsync(
            User, detail, new SurveyOperationRequirement(SurveyOperation.Preview));
        return auth.Succeeded ? (null, detail) : (Forbid(), null);
    }

    [HttpGet("Preview/{id:guid}")]
    public async Task<IActionResult> Preview(Guid id, string? culture)
    {
        var access = await RequirePreviewAsync(id);
        if (access.Error is not null) return access.Error;

        var detail = access.Detail!;
        var editable = detail.Editable;
        var resolvedCulture = SurveyPageViewModelFactory.ResolveCulture(culture, editable.DefaultCulture);
        var vm = new SurveyIntroViewModel
        {
            Title = editable.Title.Resolve(resolvedCulture, editable.DefaultCulture),
            Intro = editable.Intro.Resolve(resolvedCulture, editable.DefaultCulture),
            Culture = resolvedCulture,
            AllowAnonymous = editable.AllowAnonymous,
            ShowAnonymitySelector = editable.AllowAnonymous,
            IsAsociadoVote = editable.IsAsociadoVote,
            IsPreview = true,
            PreviewSurveyId = detail.Id,
        };
        return View("~/Views/Survey/Intro.cshtml", vm);
    }

    [HttpGet("Preview/{id:guid}/Page")]
    public async Task<IActionResult> PreviewPage(Guid id, string? culture, int? page)
    {
        var access = await RequirePreviewAsync(id);
        if (access.Error is not null) return access.Error;

        var detail = access.Detail!;
        var editable = detail.Editable;
        var pages = SurveyWizardFlow.OrderedPages(editable.Questions);
        if (pages.Count == 0)
            return RedirectToAction(nameof(PreviewThankYou), new { id, culture });

        var selectedPage = page is not null && pages.Contains(page.Value) ? page.Value : pages[0];
        var resolvedCulture = SurveyPageViewModelFactory.ResolveCulture(culture, editable.DefaultCulture);
        var state = new SurveyWizardState
        {
            SurveyId = id,
            Culture = resolvedCulture,
            CurrentPage = selectedPage,
        };
        var questions = editable.Questions
            .Where(question => question.PageNumber == selectedPage)
            .OrderBy(question => question.Order)
            .ToList();
        var vm = SurveyPageViewModelFactory.Build(
            state, editable, questions, pages, isPublic: false, routeKey: string.Empty,
            isPreview: true, previewSurveyId: id);
        return View("~/Views/Survey/Page.cshtml", vm);
    }

    [HttpGet("Preview/{id:guid}/ThankYou")]
    public async Task<IActionResult> PreviewThankYou(Guid id, string? culture)
    {
        var access = await RequirePreviewAsync(id);
        if (access.Error is not null) return access.Error;

        var detail = access.Detail!;
        var editable = detail.Editable;
        var resolvedCulture = SurveyPageViewModelFactory.ResolveCulture(culture, editable.DefaultCulture);
        var thankYou = editable.ThankYou.Resolve(resolvedCulture, editable.DefaultCulture);
        var vm = new SurveyThankYouViewModel
        {
            Title = editable.Title.Resolve(resolvedCulture, editable.DefaultCulture),
            ThankYou = thankYou,
            IsPreview = true,
            PreviewSurveyId = id,
        };
        return View("~/Views/Survey/ThankYou.cshtml", vm);
    }

    [HttpPost("Preview/{id:guid}/Email")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendPreviewEmail(
        Guid id,
        [FromServices] ISurveyPreviewEmailService previewEmailService)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        var access = await RequirePreviewAsync(id);
        if (access.Error is not null) return access.Error;

        var result = await previewEmailService.SendToUserAsync(id, actorId);
        if (result.RecipientEmail is not null)
            SetSuccess(localizer["Surveys_PreviewEmailQueued", result.RecipientEmail]);
        else
        {
            logger.LogWarning("Survey preview email rejected for survey {SurveyId}, user {UserId}: {Reason}",
                id, actorId, result.ErrorKey);
            SetError(localizer[result.ErrorKey ?? "Surveys_PreviewQueueFailed"]);
        }

        // Send is for readers of every survey, so an author who rehearsed their own invitation goes to the builder.
        return RedirectToAction(
            SurveysRoles.SeesEverySurvey(User) ? nameof(Send) : nameof(Edit), new { id });
    }

    [HttpGet("Preview/{id:guid}/Email")]
    public async Task<IActionResult> PreviewEmail(
        Guid id,
        [FromServices] ISurveyPreviewEmailService previewEmailService)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        var access = await RequirePreviewAsync(id);
        if (access.Error is not null) return access.Error;

        var result = await previewEmailService.PreviewForUserAsync(id, actorId);
        if (result.Preview is null)
        {
            logger.LogWarning("Survey email preview rejected for survey {SurveyId}, user {UserId}: {Reason}",
                id, actorId, result.ErrorKey);
            SetError(localizer[result.ErrorKey ?? "Surveys_PreviewFailed"]);
            return RedirectToAction(nameof(Edit), new { id });
        }
        var message = result.Preview;
        return View("EmailPreview", new SurveyEmailPreviewViewModel
        {
            SurveyId = id,
            Recipient = message.RecipientEmail,
            Subject = message.Subject,
            HtmlBody = message.HtmlBody,
        });
    }

    [HttpPost("Save")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(55 * 1024 * 1024)] // Five 10 MB Information images plus multipart overhead; service enforces each image cap.
    public async Task<IActionResult> Save(SurveyBuilderViewModel model, string? submitAction)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid survey builder form for user {UserId}, survey {SurveyId}", actorId, model.Id);
            await PrepareBuilderForRenderAsync(model);
            return View("Builder", model);
        }

        if (model.Id is { } existingId)
        {
            var existingDetail = await surveyService.GetForEditAsync(existingId);
            if (existingDetail is null) return NotFound();

            var auth = await authorizationService.AuthorizeAsync(
                User, existingDetail, new SurveyOperationRequirement(SurveyOperation.Edit));
            if (!auth.Succeeded) return Forbid();
        }

        var input = model.ToEditInput(OrgZone);
        var result = model.Id is null
            ? await surveyService.CreateAsync(input, actorId)
            : await surveyService.UpdateAsync(model.Id.Value, input, CurrentViewer(actorId));
        if (!result.Succeeded)
        {
            var error = result.Error;
            logger.LogWarning("Survey save rejected for {SurveyId}: {Reason}", model.Id, error?.DiagnosticMessage);
            ModelState.AddModelError(ErrorField(error), error?.Key is { } key
                ? localizer[key, error.Args].Value
                : localizer["Surveys_Validation_SaveFailed"].Value);
            await PrepareBuilderForRenderAsync(model);
            return View("Builder", model);
        }
        var id = result.SurveyId!.Value;

        if (string.Equals(submitAction, "save-check", StringComparison.Ordinal))
        {
            SetSuccess(localizer[model.Id is null ? "Surveys_Created" : "Surveys_Saved"]);
            return RedirectToAction(nameof(Check), new { id });
        }

        SetSuccess(localizer[model.Id is null ? "Surveys_Created" : "Surveys_Saved"]);

        // Send is for readers of every survey: an author who posts save-review anyway lands back
        // on the builder rather than on a 403.
        return string.Equals(submitAction, "save-review", StringComparison.Ordinal)
                && SurveysRoles.SeesEverySurvey(User)
            ? RedirectToAction(nameof(Send), new { id })
            : RedirectToAction(nameof(Edit), new { id });
    }

    private static string ErrorField(SurveyAuthoringError? error) => error?.Key switch
    {
        "Surveys_Admin_Builder_Error_TeamRequired" => nameof(SurveyBuilderViewModel.AudienceTeamId),
        "Surveys_Admin_Builder_Error_LoggedInSinceRequired" => nameof(SurveyBuilderViewModel.AudienceLoggedInSince),
        _ => string.Empty,
    };

    [HttpGet("Translate/{id:guid}")]
    public async Task<IActionResult> Translate(Guid id, string? culture)
    {
        var access = await RequireTranslateAsync(id);
        if (access.Error is not null) return access.Error;

        return View(TranslateModel(access.Detail!, culture, posted: null));
    }

    /// <summary><paramref name="posted"/> refills the form after a refused save, so no typed translation is lost.</summary>
    private static SurveyTranslateViewModel TranslateModel(
        SurveyDetail detail, string? culture, IReadOnlyDictionary<string, string>? posted)
    {
        var survey = detail.Editable;
        var source = survey.DefaultCulture;
        var others = CultureCatalog.SupportedCultureCodes
            .Where(c => !string.Equals(c, source, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var target = others.FirstOrDefault(c => string.Equals(c, culture, StringComparison.OrdinalIgnoreCase))
            ?? others[0];
        var texts = SurveyTexts.List(survey)
            .Where(text => SurveyTexts.Text(text.Text, source).Length > 0)
            .ToList();

        return new SurveyTranslateViewModel
        {
            Id = detail.Id,
            Title = survey.Title.Resolve(source, source),
            DefaultCulture = source,
            Culture = target,
            CanCheck = detail.Status is SurveyStatus.Draft or SurveyStatus.PendingApproval,
            Cultures = others
                .Select(c => (c, texts.Count(text => SurveyTexts.Text(text.Text, c).Length == 0)))
                .ToList(),
            Fields = texts
                .Select(text => new SurveyTranslateField(text.Key, text.Kind, text.QuestionNumber,
                    SurveyTexts.Text(text.Text, source),
                    posted?.GetValueOrDefault(text.Key) ?? SurveyTexts.Text(text.Text, target)))
                .ToList(),
        };
    }

    [HttpPost("Translate/{id:guid}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTranslations(Guid id, string culture, Dictionary<string, string> texts)
    {
        var access = await RequireTranslateAsync(id);
        if (access.Error is not null) return access.Error;

        var result = await surveyService.SaveTranslationsAsync(id, culture, texts, CurrentViewer(access.ActorId));
        if (result.Succeeded)
        {
            SetSuccess(localizer["Surveys_Translate_Saved"]);
            return RedirectToAction(nameof(Translate), new { id, culture });
        }

        logger.LogWarning("Survey translations rejected for {SurveyId}: {Reason}", id, result.Error?.DiagnosticMessage);
        ModelState.AddModelError(string.Empty, result.Error?.Key is { } key
            ? localizer[key, result.Error.Args].Value
            : localizer["Surveys_Validation_SaveFailed"].Value);
        return View(nameof(Translate), TranslateModel(access.Detail!, culture, texts));
    }

    [HttpPost("Translate/{id:guid}/Fill")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FillTranslations(Guid id, string? culture)
    {
        var access = await RequireTranslateAsync(id);
        if (access.Error is not null) return access.Error;

        try
        {
            var filled = await surveyService.PreFillTranslationsAsync(
                id, CultureCatalog.SupportedCultureCodes, CurrentViewer(access.ActorId));
            SetSuccess(filled > 0
                ? localizer["Surveys_Translate_Filled", filled]
                : localizer["Surveys_Translate_NothingToFill"].Value);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning("Survey translation failed for {SurveyId}: {Reason}", id, ex.Message);
            SetError(localizer["Surveys_Translate_FillFailed"]);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Survey translation failed for survey {SurveyId}", id);
            SetError(localizer["Surveys_Translate_FillFailed"]);
        }
        return RedirectToAction(nameof(Translate), new { id, culture });
    }

    /// <summary>Translating is editing; an Asociado vote out of Draft is frozen, so it has nothing to translate.</summary>
    private async Task<(IActionResult? Error, SurveyDetail? Detail, Guid ActorId)> RequireTranslateAsync(Guid id)
    {
        if (GetCurrentUserId() is not { } actorId) return (Forbid(), null, Guid.Empty);
        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return (NotFound(), null, actorId);
        if (detail.Editable.IsAsociadoVote && detail.Status != SurveyStatus.Draft) return (Forbid(), null, actorId);
        var auth = await authorizationService.AuthorizeAsync(User, detail, new SurveyOperationRequirement(SurveyOperation.Edit));
        return auth.Succeeded ? (null, detail, actorId) : (Forbid(), null, actorId);
    }

    [HttpPost("Open/{id:guid}")]
    [Authorize(Policy = SurveysPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Open(Guid id, bool continueToSend)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();
        var opened = await RunStatusTransitionAsync(id, () => surveyService.OpenAsync(id, actorId), "Survey opened.");
        return opened && continueToSend
            ? RedirectToAction(nameof(Send), new { id })
            : RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost("Close/{id:guid}")]
    [Authorize(Policy = SurveysPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Close(Guid id)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();
        await RunStatusTransitionAsync(id, () => surveyService.CloseAsync(id, actorId), "Survey closed.");
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpGet("Send/{id:guid}")]
    [Authorize(Policy = SurveysPolicies.Read)]
    public async Task<IActionResult> Send(Guid id)
    {
        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return NotFound();

        var newRecipientCount = await invitations.PreviewAudienceCountAsync(id);
        var statuses = await invitations.GetInviteStatusesAsync(id);
        var audienceTeamName = detail.Editable.AudienceType == SurveyAudienceType.Team
            && detail.Editable.AudienceTeamId is { } teamId
                ? (await teamService.GetTeamAsync(teamId))?.Name
                : null;

        var vm = new SurveySendViewModel
        {
            Id = detail.Id,
            Title = detail.Editable.Title.Resolve(detail.Editable.DefaultCulture, detail.Editable.DefaultCulture),
            Status = detail.Status,
            AudienceType = detail.Editable.AudienceType,
            AudienceTeamName = audienceTeamName,
            AudienceLoggedInSince = detail.Editable.AudienceLoggedInSince?.InZone(OrgZone).Date,
            NewRecipientCount = newRecipientCount,
            Invitations = statuses.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            IsAsociadoVote = detail.Editable.IsAsociadoVote,
            CanManage = SurveysRoles.ManagesEverySurvey(User),
        };
        return View(vm);
    }

    [HttpPost("Send/{id:guid}")]
    [ActionName(nameof(Send))]
    [Authorize(Policy = SurveysPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendInvites(Guid id)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();

        var result = await invitations.SendInvitesAsync(id, actorId);
        if (result.Succeeded)
        {
            var message = $"Processed {result.InvitationsProcessed} invitation(s); {result.EmailsQueued} email(s) queued, {result.Failed} failed.";
            if (result.Failed > 0) SetError(message);
            else SetSuccess(message);
        }
        else
        {
            logger.LogWarning("Send invites rejected for survey {SurveyId}: {Reason}", id, result.Refusal);
            SetError(result.Refusal!);
        }
        return RedirectToAction(nameof(Send), new { id });
    }

    [HttpGet("Results/{id:guid}")]
    public async Task<IActionResult> Results(
        Guid id,
        SurveyResultsScope scope = SurveyResultsScope.Combined)
    {
        var auth = await AuthorizeResultsAsync(id, SurveyOperation.ViewResults);
        if (auth is not null)
        {
            // Someone who may not read the full results still sees the counts a closed survey shares.
            if (await AuthorizeResultsAsync(id, SurveyOperation.ViewSharedResults) is not null) return auth;
            var shared = await surveyResults.GetSharedResultsAsync(id);
            return shared is null ? NotFound() : View(SurveyResultsBuilder.Build(shared, OrgZone));
        }

        var results = await surveyResults.GetScopedResultsAsync(id, scope);
        if (results is null) return NotFound();

        var vm = SurveyResultsBuilder.Build(results, OrgZone);
        vm.CanExport = await AuthorizeResultsAsync(id, SurveyOperation.ExportResults) is null;
        return View(vm);
    }

    [HttpPost("Results/{id:guid}/RankedAvailability")]
    [Authorize(Policy = SurveysPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RankedAvailability(
        Guid id,
        Guid questionId,
        List<string>? unavailableValues)
    {
        if (GetCurrentUserId() is not { } actorId) return Forbid();
        var result = await surveyService.SetRankedAvailabilityAsync(
            id,
            questionId,
            unavailableValues ?? [],
            CurrentViewer(actorId));
        if (result.Succeeded)
        {
            SetSuccess("Candidate availability updated; ranked results were recalculated.");
        }
        else
        {
            logger.LogWarning(
                "Ranked availability update rejected for survey {SurveyId}, question {QuestionId}: {Reason}",
                id, questionId, result.Error?.DiagnosticMessage);
            SetError(result.Error?.DiagnosticMessage ?? "Candidate availability could not be updated.");
        }
        return RedirectToAction(nameof(Results), new { id });
    }

    [HttpGet("Results/{id:guid}/Export.csv")]
    public async Task<IActionResult> ExportCsv(Guid id)
    {
        var auth = await AuthorizeResultsAsync(id, SurveyOperation.ExportResults);
        if (auth is not null) return auth;

        if (GetCurrentUserId() is not { } actorId) return Unauthorized();
        var export = await surveyResults.GetResponseExportAsync(id, actorId);
        if (export is null) return NotFound();

        var bytes = SurveyCsvExportBuilder.Build(export);
        return File(bytes, "text/csv", $"survey-{id}.csv");
    }

    [HttpGet("Results/{id:guid}/Export.json")]
    public async Task<IActionResult> ExportJson(Guid id)
    {
        var auth = await AuthorizeResultsAsync(id, SurveyOperation.ExportResults);
        if (auth is not null) return auth;

        if (GetCurrentUserId() is not { } actorId) return Unauthorized();
        var export = await surveyResults.GetResponseExportAsync(id, actorId);
        if (export is null) return NotFound();

        return File(SurveyJsonExportBuilder.Build(export), "application/json", $"survey-{id}.json");
    }

    /// <summary>Returns the 404/403 to short-circuit on, or null to proceed.</summary>
    private async Task<IActionResult?> AuthorizeResultsAsync(Guid id, SurveyOperation operation)
    {
        var detail = await surveyService.GetForEditAsync(id);
        if (detail is null) return NotFound();

        var auth = await authorizationService.AuthorizeAsync(User, detail, new SurveyOperationRequirement(operation));
        return auth.Succeeded ? null : Forbid();
    }

    private async Task<bool> RunStatusTransitionAsync(Guid id, Func<Task<SurveyReviewResult>> transition, string success)
    {
        var result = await transition();
        if (!result.Succeeded)
        {
            logger.LogWarning("Status transition rejected for survey {SurveyId}: {Reason}", id, result.Refusal);
            SetError(result.Refusal!);
            return false;
        }

        SetSuccess(success);
        return true;
    }

    private async Task<IReadOnlyList<TeamInfo>> LoadTeamsAsync()
    {
        var teams = await teamService.GetTeamsAsync();
        return teams.Values
            .Where(t => t.IsActive)
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task PrepareBuilderForRenderAsync(
        SurveyBuilderViewModel model)
    {
        model.Teams = await LoadTeamsAsync();
        model.HasSavedAnswers = model.Id is { } id
            && await surveyService.HasSavedAnswersAsync(id);
        model.ManagesEverySurvey = SurveysRoles.ManagesEverySurvey(User);
        var detail = model.Id.HasValue ? await surveyService.GetForEditAsync(model.Id.Value) : null;
        if (GetCurrentUserId() is { } userId)
            model.MadeForChoices = await surveyService.GetMadeForChoicesAsync(
                userId, detail?.Editable.MadeForId ?? model.MadeForId);
        model.CanSubmit = detail is not null && (await authorizationService.AuthorizeAsync(
            User, detail, new SurveyOperationRequirement(SurveyOperation.Submit))).Succeeded;
    }

}
