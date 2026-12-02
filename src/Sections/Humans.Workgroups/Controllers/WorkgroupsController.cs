using Microsoft.AspNetCore.Mvc.ModelBinding;
using Humans.Workgroups.Authorization;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Controllers;
using Humans.Calendar;
using Humans.Calendar.Contracts;
using Humans.Governance.Contracts;
using Humans.Holded.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Models;
using Humans.Workgroups.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Workgroups.Controllers;

[Authorize(Policy = PolicyNames.AppAccess)]
[Route("Workgroups")]
internal sealed class WorkgroupsController(
    IWorkgroupService workgroups,
    IUserService users,
    ISystemRoleService roles,
    IGovernanceService governance,
    IStringLocalizer<WorkgroupsResource> localizer,
    IStringLocalizer<CalendarResource> calendarLocalizer,
    ISettingsService settings,
    IClock clock,
    IAuthorizationService authorization,
    ILogger<WorkgroupsController> logger) : HumansControllerBase(users)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;

        var register = await workgroups.GetRegisterAsync();
        return View(RegisterViewModel.Build(register, user.Id, clock.GetCurrentInstant()));
    }

    [HttpGet("Apply")]
    public async Task<IActionResult> Apply()
    {
        var (error, _) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        return View(new WorkgroupFormViewModel());
    }

    [HttpPost("Apply")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Apply(WorkgroupFormViewModel model)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid Workgroup application form for user {UserId}", user.Id);
            return View(model);
        }

        return await FormAsync(model, async () =>
        {
            var mutation = await workgroups.ApplyAsync(user.Id, model.ToApplication());
            if (mutation.Refusal is not null) return (mutation, null);
            var id = mutation.Value;
            var created = await workgroups.GetByIdAsync(id);
            return (mutation, RedirectToAction(nameof(Details), new { slug = created?.Slug ?? id.ToString() }));
        }, "Workgroups_Applied");
    }

    [HttpGet("{slug}")]
    public async Task<IActionResult> Details(string slug)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;

        if (await ResolveAsync(slug) is not { } workgroup) return NotFound();

        var people = await PeopleAsync(workgroup);
        var board = await roles.GetActiveUserIdsInRoleAsync(RoleNames.Board);
        var canAdminister = await MayAdministerAsync(workgroup);
        var tiers = await governance.GetMembershipTiersAsync();
        var canSeeBudget = canAdminister
            || tiers.GetValueOrDefault(user.Id) is MembershipTier.Colaborador or MembershipTier.Asociado;
        IReadOnlyList<HoldedChartAccountInfo> accounts = canAdminister
            ? await workgroups.ListExpenseAccountsAsync()
            : [];

        return View(new WorkgroupPageViewModel
        {
            Workgroup = workgroup,
            Now = clock.GetCurrentInstant(),
            CurrentUserId = user.Id,
            People = people,
            Tiers = tiers,
            BoardUserIds = board.ToHashSet(),
            IsMember = workgroup.IsMember(user.Id),
            IsPendingMember = workgroup.IsPendingMember(user.Id),
            CanAdminister = canAdminister,
            CanDoMemberWork = await MayDoMemberWorkAsync(workgroup),
            CanManageMembers = (await authorization.AuthorizeAsync(User, workgroup, WorkgroupOperationRequirement.ManageMembership)).Succeeded,
            CanSeeBudget = canSeeBudget,
            ExpenseAccounts = accounts,
            OrganisationZone = await OrganisationZoneAsync()
        });
    }

    [HttpPost("{slug}/Join")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Join(string slug) =>
        ActAsync(slug, (id, userId) => workgroups.JoinAsync(id, userId), "Workgroups_Joined",
             memberOnly: false);

    [HttpPost("{slug}/Leave")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Leave(string slug, Guid? replacementCoordinatorUserId) =>
        ActAsync(slug,
            (id, userId) => workgroups.LeaveAsync(id, userId, replacementCoordinatorUserId),
            "Workgroups_Left", memberOnly: false);

    [HttpPost("{slug}/RequestStatus")]
    [Authorize(Policy = PolicyNames.BoardOrAdmin)]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> RequestStatus(string slug, string? question) =>
        ActAsync(slug, (id, userId) => workgroups.RequestStatusAsync(id, userId, question),
            "Workgroups_StatusRequested", memberOnly: false);

    [HttpPost("{slug}/Members/{userId:guid}/Approve")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> ApproveMember(string slug, Guid userId) =>
        ManageMembersAsync(slug,
            (id, actorId) => workgroups.ApproveMemberAsync(id, actorId, userId),
            "Workgroups_MemberApproved");

    [HttpPost("{slug}/Members/{userId:guid}/Decline")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeclineMember(string slug, Guid userId) =>
        ManageMembersAsync(slug,
            (id, actorId) => workgroups.DeclineMemberAsync(id, actorId, userId),
            "Workgroups_MemberDeclined");

    [HttpPost("{slug}/Members/Add")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> AddMember(string slug, Guid? userId) =>
        ManageMembersAsync(slug,
            (id, actorId) => userId is { } added
                ? workgroups.AddMemberAsync(id, actorId, added)
                : Task.FromResult(new WorkgroupMutationResult(new WorkgroupRefusal(WorkgroupErrorKeys.NotFound))),
            "Workgroups_MemberAdded");

    [HttpGet("{slug}/Edit")]
    public async Task<IActionResult> Edit(string slug)
    {
        var (error, _, workgroup) = await ResolveMemberWorkAsync(slug);
        if (error is not null) return error;

        return View(WorkgroupFormViewModel.FromWorkgroup(workgroup));
    }

    [HttpPost("{slug}/Edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(string slug, WorkgroupFormViewModel model)
    {
        var (error, user, workgroup) = await ResolveMemberWorkAsync(slug);
        if (error is not null) return error;
        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid register edit for Workgroup {WorkgroupId}", workgroup.Id);
            return View(model);
        }

        return await FormAsync(model, async () =>
        {
            var mutation = await workgroups.EditRegisterAsync(workgroup.Id, user.Id, model.ToEdit());
            if (mutation.Refusal is not null) return (mutation, null);
            // The name may have re-slugged the group, so the redirect asks by id.
            var saved = await workgroups.GetByIdAsync(workgroup.Id);
            return (mutation, RedirectToAction(nameof(Details), new { slug = saved?.Slug ?? slug }));
        }, "Workgroups_Saved");
    }

    [HttpPost("{slug}/Coordinators")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Coordinators(string slug, Guid?[] coordinatorUserIds) =>
        ActAsync(slug,
            (id, userId) => workgroups.SetCoordinatorsAsync(id, userId, coordinatorUserIds.OfType<Guid>().ToArray()),
            "Workgroups_CoordinatorsSaved");

    [HttpGet("{slug}/Meetings/Create")]
    public async Task<IActionResult> CreateMeeting(string slug)
    {
        var zone = await OrganisationZoneAsync();
        // The next whole hour, so the default never starts in the past.
        var now = clock.GetCurrentInstant().InZone(zone).LocalDateTime;
        var start = now.Date.At(new LocalTime(now.Hour, 0)).PlusHours(1).InZoneLeniently(zone).ToInstant();
        return await MemberFormAsync(slug, w => MeetingFormViewModel.New(w.Slug, start, zone), MeetingForm);
    }

    [HttpGet("{slug}/Meetings/{id:guid}/Edit")]
    public async Task<IActionResult> EditMeeting(string slug, Guid id)
    {
        var zone = await OrganisationZoneAsync();
        return await MemberFormAsync(slug, w => w.Meetings.FirstOrDefault(m => m.Id == id) is { } meeting
            ? MeetingFormViewModel.FromMeeting(w.Slug, meeting, zone)
            : null, MeetingForm);
    }

    [HttpPost("{slug}/Meetings/Save")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMeeting(string slug, MeetingFormViewModel model)
    {
        var (error, user, workgroup) = await ResolveMemberWorkAsync(slug);
        if (error is not null) return error;
        if (model.Id is { } editing && !workgroup.Meetings.Any(m => m.Id == editing)) return NotFound();
        var times = CalendarEventForm.Resolve(model, ModelState, calendarLocalizer);
        if (times is null || !ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid meeting form for workgroup {WorkgroupId}, user {UserId}", workgroup.Id, user.Id);
            return View(MeetingForm, model);
        }

        return await FormAsync(model, async () =>
        {
            WorkgroupMutationResult mutation;
            if (model.Id is { } id)
                mutation = await workgroups.UpdateMeetingAsync(id, user.Id, model.ToSave(times));
            else
                mutation = await workgroups.CreateMeetingAsync(workgroup.Id, user.Id, model.ToSave(times));
            return (mutation, RedirectToAction(nameof(Details), new { slug = workgroup.Slug }));
        }, "Workgroups_MeetingSaved", MeetingForm);
    }

    [HttpPost("{slug}/Meetings/{id:guid}/Delete")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteMeeting(string slug, Guid id) =>
        ActAsync(slug, (_, userId) => workgroups.DeleteMeetingAsync(id, userId),
            "Workgroups_MeetingDeleted", owns: w => w.Meetings.Any(m => m.Id == id));

    /// <summary>With <paramref name="meetingId"/>, starts meeting notes for its occurrence on <paramref name="on"/>.</summary>
    [HttpGet("{slug}/Log/Add")]
    public Task<IActionResult> AddLogEntry(string slug, Guid? meetingId, LocalDate? on) =>
        MemberFormAsync(slug, w =>
        {
            var today = clock.GetCurrentInstant().InUtc().Date;
            if (meetingId is null) return new LogEntryFormViewModel { Slug = w.Slug, OccurredOn = today };
            return w.Meetings.FirstOrDefault(m => m.Id == meetingId) is { } meeting
                ? LogEntryFormViewModel.ForMeetingNotes(w.Slug, meeting, on ?? today)
                : null;
        }, LogEntryForm);

    [HttpGet("{slug}/Log/{id:guid}/Edit")]
    public Task<IActionResult> EditLogEntry(string slug, Guid id) =>
        MemberFormAsync(slug, w => w.LogEntries.FirstOrDefault(e => e.Id == id) is { } entry
            ? LogEntryFormViewModel.FromEntry(w.Slug, entry)
            : null, LogEntryForm);

    [HttpPost("{slug}/Log/Save")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveLogEntry(string slug, LogEntryFormViewModel model)
    {
        var (error, user, workgroup) = await ResolveMemberWorkAsync(slug);
        if (error is not null) return error;
        if (model.Id is { } editing && !workgroup.LogEntries.Any(e => e.Id == editing)) return NotFound();
        if (!ModelState.IsValid) return View(LogEntryForm, model);

        return await FormAsync(model, async () =>
        {
            WorkgroupMutationResult mutation;
            if (model.Id is { } id)
                mutation = await workgroups.UpdateLogEntryAsync(id, user.Id, model.ToSave());
            else
                mutation = await workgroups.AddLogEntryAsync(workgroup.Id, user.Id, model.ToSave());
            return (mutation, RedirectToAction(nameof(Details), new { slug = workgroup.Slug }));
        }, "Workgroups_LogEntrySaved", LogEntryForm);
    }

    [HttpPost("{slug}/Log/{id:guid}/Delete")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteLogEntry(string slug, Guid id) =>
        ActAsync(slug, (_, userId) => workgroups.DeleteLogEntryAsync(id, userId),
            "Workgroups_LogEntryDeleted", owns: w => w.LogEntries.Any(e => e.Id == id));

    [HttpPost("{slug}/Surveys/Link")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> LinkSurvey(string slug, Guid surveyId) =>
        ActAsync(slug, (id, userId) => workgroups.LinkSurveyAsync(id, userId, surveyId),
            "Workgroups_SurveyLinked");

    [HttpPost("{slug}/Done")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Done(string slug, [BindRequired] WorkgroupDormantReason reason) =>
        ActAsync(slug, (id, userId) => workgroups.MarkDoneAsync(id, userId, reason),
            "Workgroups_MarkedDone");

    [HttpGet("{slug}/Documents/{id:guid}")]
    public async Task<IActionResult> Document(string slug, Guid id)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        if (await ResolveAsync(slug) is not { } workgroup) return NotFound();
        if (workgroup.Documents.FirstOrDefault(d => d.Id == id) is not { } document) return NotFound();

        var isMember = workgroup.IsMember(user.Id);
        var canAdminister = await MayAdministerAsync(workgroup);
        // A draft isn't the register's business yet; a sensitive group's documents never are.
        if ((document.Status == WorkgroupDocumentStatus.Draft || workgroup.IsSensitive) && !isMember && !canAdminister)
            return NotFound();

        return View(new DocumentPageViewModel
        {
            Workgroup = workgroup,
            Document = document,
            Now = clock.GetCurrentInstant(),
            CurrentUserId = user.Id,
            IsMember = isMember,
            CanAdminister = canAdminister,
            CanDoMemberWork = await MayDoMemberWorkAsync(workgroup)
        });
    }

    [HttpGet("{slug}/Documents/Create")]
    public Task<IActionResult> CreateDocument(string slug) =>
        MemberFormAsync(slug, w => new DocumentFormViewModel { Slug = w.Slug }, DocumentForm);

    [HttpGet("{slug}/Documents/{id:guid}/Edit")]
    public Task<IActionResult> EditDocument(string slug, Guid id) =>
        MemberFormAsync(slug, w => w.Documents.FirstOrDefault(d => d.Id == id) is { } document
            ? DocumentFormViewModel.FromDocument(w.Slug, document)
            : null, DocumentForm);

    [HttpPost("{slug}/Documents/Save")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDocument(string slug, DocumentFormViewModel model)
    {
        var (error, user, workgroup) = await ResolveMemberWorkAsync(slug);
        if (error is not null) return error;
        if (model.Id is { } editing && !workgroup.Documents.Any(d => d.Id == editing)) return NotFound();
        if (!ModelState.IsValid) return View(DocumentForm, model);

        return await FormAsync(model, async () =>
        {
            var id = model.Id;
            WorkgroupMutationResult mutation;
            if (id is { } existing)
                mutation = await workgroups.UpdateDocumentAsync(existing, user.Id, model.ToSave());
            else
            {
                var created = await workgroups.CreateDocumentAsync(workgroup.Id, user.Id, model.ToSave());
                mutation = created;
                id = created.Value;
            }
            return (mutation, RedirectToAction(nameof(Document), new { slug = workgroup.Slug, id }));
        }, "Workgroups_DocumentSaved", DocumentForm);
    }

    [HttpPost("{slug}/Documents/{id:guid}/Publish")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> PublishDocument(string slug, Guid id) =>
        ActAsync(slug, (_, userId) => workgroups.PublishDocumentAsync(id, userId),
            "Workgroups_DocumentPublished", documentId: id, owns: OwnsDocument(id));

    [HttpPost("{slug}/Documents/{id:guid}/OpenComments")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> OpenComments(
        string slug, Guid id, Instant opensAt, Instant closesAt, string? categories) =>
        ActAsync(slug, (_, userId) => workgroups.OpenCommentsAsync(id, userId,
                new WorkgroupCommentWindow(opensAt, closesAt, SplitCategories(categories))),
            "Workgroups_CommentsOpened", documentId: id, owns: OwnsDocument(id));

    [HttpPost("{slug}/Documents/{id:guid}/CloseComments")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> CloseComments(string slug, Guid id) =>
        ActAsync(slug, (_, userId) => workgroups.CloseCommentsAsync(id, userId),
            "Workgroups_CommentsClosed", documentId: id, owns: OwnsDocument(id));

    [HttpPost("{slug}/Documents/{id:guid}/Deliver")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeliverDocument(string slug, Guid id) =>
        ActAsync(slug, (_, userId) => workgroups.DeliverDocumentAsync(id, userId),
            "Workgroups_DocumentDelivered", documentId: id, owns: OwnsDocument(id));

    [HttpPost("{slug}/Documents/{id:guid}/Comments")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> AddComment(
        string slug, Guid id, string? category, string? body) =>
        ActAsync(slug, (_, userId) => workgroups.AddCommentAsync(id, userId, category ?? string.Empty, body ?? string.Empty),
            "Workgroups_CommentAdded", documentId: id, memberOnly: false, owns: OwnsDocument(id));

    [HttpPost("{slug}/Documents/{id:guid}/Comments/RespondCategory")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> RespondToCategory(
        string slug,
        Guid id,
        string? category,
        [BindRequired] WorkgroupCommentDisposition disposition,
        string? response) =>
        ActAsync(slug,
            (_, userId) => workgroups.RespondToCategoryAsync(id, userId, category ?? string.Empty, disposition, response),
            "Workgroups_CommentsAnswered", documentId: id, owns: OwnsDocument(id));

    [HttpPost("{slug}/Comments/{id:guid}/Respond")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> RespondToComment(
        string slug,
        Guid id,
        Guid documentId,
        [BindRequired] WorkgroupCommentDisposition disposition,
        string? response) =>
        ActAsync(slug, (_, userId) => workgroups.RespondToCommentAsync(id, userId, disposition, response),
            "Workgroups_CommentAnswered", documentId: documentId, owns: OwnsComment(documentId, id));

    [HttpPost("{slug}/Comments/{id:guid}/Hide")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> HideComment(
        string slug, Guid id, Guid documentId, string? reason) =>
        ActAsync(slug, (_, userId) => workgroups.HideCommentAsync(id, userId, reason ?? string.Empty),
            "Workgroups_CommentHidden", documentId: documentId, owns: OwnsComment(documentId, id));

    /// <summary>Also answers to the group's id, so a link from before a rename still lands.</summary>
    private async Task<WorkgroupInfo?> ResolveAsync(string slug) =>
        Guid.TryParse(slug, out var id)
            ? await workgroups.GetByIdAsync(id)
            : await workgroups.GetBySlugAsync(slug);

    private async Task<(IActionResult? Error, UserInfo User, WorkgroupInfo Workgroup)> ResolveMemberWorkAsync(
        string slug, bool memberOnly = true)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return (error, null!, null!);
        var workgroup = await ResolveAsync(slug);
        if (workgroup is null) return (NotFound(), null!, null!);
        if (memberOnly && !await MayDoMemberWorkAsync(workgroup)) return (Forbid(), null!, null!);
        return (null, user, workgroup);
    }

    private async Task<bool> MayAdministerAsync(WorkgroupInfo workgroup) =>
        (await authorization.AuthorizeAsync(User, workgroup, WorkgroupOperationRequirement.Administer)).Succeeded;

    private async Task<bool> MayDoMemberWorkAsync(WorkgroupInfo workgroup) =>
        (await authorization.AuthorizeAsync(User, workgroup, WorkgroupOperationRequirement.Member)).Succeeded;

    /// <summary>The nested id must belong to this group.</summary>
    private static Func<WorkgroupInfo, bool> OwnsDocument(Guid documentId) =>
        w => w.Documents.Any(d => d.Id == documentId);

    private static Func<WorkgroupInfo, bool> OwnsComment(Guid documentId, Guid commentId) =>
        w => w.Documents.Any(d => d.Id == documentId && d.Comments.Any(c => c.Id == commentId));

    private static IReadOnlyList<string> SplitCategories(string? categories) =>
        (categories ?? string.Empty)
            .Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    private async Task<IReadOnlyDictionary<Guid, UserInfo>> PeopleAsync(
        WorkgroupInfo workgroup)
    {
        var ids = workgroup.Members.Select(m => m.UserId).Distinct().ToList();

        return ids.Count == 0
            ? new Dictionary<Guid, UserInfo>()
            : await UserService.GetUserInfosAsync(ids);
    }

    private async Task<IActionResult> MemberFormAsync<TModel>(
        string slug, Func<WorkgroupInfo, TModel?> build, string viewName)
        where TModel : class
    {
        var (error, _, workgroup) = await ResolveMemberWorkAsync(slug);
        if (error is not null) return error;

        return build(workgroup) is { } model ? View(viewName, model) : NotFound();
    }

    private async Task<IActionResult> ActAsync<T>(
        string slug,
        Func<Guid, Guid, Task<T>> action,
        string successKey,
        Guid? documentId = null,
        bool memberOnly = true,
        Func<WorkgroupInfo, bool>? owns = null) where T : WorkgroupMutationResult
    {
        var (error, user, workgroup) = await ResolveMemberWorkAsync(slug, memberOnly);
        if (error is not null) return error;
        if (owns is not null && !owns(workgroup)) return NotFound();

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed workgroup {Action} input for user {UserId}, workgroup {WorkgroupId}",
                ActionName(), user.Id, workgroup.Id);
            return BadRequest(ModelState);
        }

        Flash(await action(workgroup.Id, user.Id), successKey);

        return documentId is { } id
            ? RedirectToAction(nameof(Document), new { slug = workgroup.Slug, id })
            : RedirectToAction(nameof(Details), new { slug = workgroup.Slug });
    }

    private async Task<IActionResult> ManageMembersAsync(
        string slug, Func<Guid, Guid, Task<WorkgroupMutationResult>> action, string successKey)
    {
        var (error, user) = await ResolveCurrentUserOrChallengeAsync();
        if (error is not null) return error;
        if (await ResolveAsync(slug) is not { } workgroup) return NotFound();
        if (!(await authorization.AuthorizeAsync(User, workgroup, WorkgroupOperationRequirement.ManageMembership)).Succeeded)
            return Forbid();

        Flash(await action(workgroup.Id, user.Id), successKey);
        return RedirectToAction(nameof(Details), new { slug = workgroup.Slug });
    }

    private async Task<IActionResult> FormAsync(
        object model, Func<Task<(WorkgroupMutationResult Mutation, IActionResult? Response)>> action,
        string successKey, string? viewName = null)
    {
        var (mutation, response) = await action();
        if (mutation.Refusal is { } refusal)
        {
            logger.LogWarning("Workgroups {Action}: rule {Rule}", ActionName(), refusal.Key);
            ModelState.AddModelError(string.Empty, localizer[refusal.Key, refusal.Args]);
            return viewName is null ? View(model) : View(viewName, model);
        }

        SetSuccess(localizer[successKey]);
        return response!;
    }

    private void Flash(WorkgroupMutationResult result, string successKey)
    {
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Workgroups {Action}: rule {Rule}", ActionName(), refusal.Key);
            SetError(localizer[refusal.Key, refusal.Args]);
        }
        else
        {
            SetSuccess(localizer[successKey]);
        }
    }

    private string ActionName() => ControllerContext.ActionDescriptor.ActionName;

    private async Task<DateTimeZone> OrganisationZoneAsync() =>
        CalendarEventForm.TryResolveZone(await settings.GetTimeZoneIdAsync()) ?? DateTimeZone.Utc;

    private const string MeetingForm = "MeetingForm";
    private const string LogEntryForm = "LogEntryForm";
    private const string DocumentForm = "DocumentForm";
}
