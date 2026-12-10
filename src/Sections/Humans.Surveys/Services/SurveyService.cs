using Humans.Google.Contracts;
using Humans.Base.Extensions;
using Humans.Audit.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;
using Humans.Surveys.Data;
using Humans.Surveys.Contracts;
using Humans.Base.Interfaces;
using NodaTime;
using Humans.Surveys.Domain;

namespace Humans.Surveys.Services;

internal sealed class SurveyService(
    ISurveyRepository repo,
    IAuditLogService auditLog,
    IClock clock,
    ILogger<SurveyService> logger,
    IUserService userService,
    SurveyAudience audience,
    ISurveyInvitations invitationDelivery,
    ISurveyInviteTokenProvider tokenProvider,
    IGoogleTranslationService translation,
    IFileStorage fileStorage,
    SurveyAccess access) : ISurveyService, IUserDataContributor, IUserMerge
{
    public Task<bool> HasSavedAnswersAsync(Guid surveyId, CancellationToken ct = default)
        => repo.HasSavedAnswersAsync(surveyId, ct);

    public async Task<int> PreFillTranslationsAsync(
        Guid surveyId, IReadOnlyList<string> targetCultures, SurveyViewer viewer, CancellationToken ct = default)
    {
        var detail = await GetForEditAsync(surveyId, ct)
            ?? throw new InvalidOperationException("Survey not found.");
        if (detail.Editable.IsAsociadoVote && detail.Status != SurveyStatus.Draft)
        {
            throw new InvalidOperationException(
                "An Asociado vote cannot be edited after it has opened.");
        }
        var (input, filled) = await FillAsync(detail.Editable, targetCultures, ct);
        if (filled == 0) return 0;

        (await UpdateAsync(surveyId, input, viewer, ct)).RequireSuccess();
        logger.LogInformation(
            "Survey {SurveyId}: pre-filled {Count} missing translations from {Source}",
            surveyId, filled, detail.Editable.DefaultCulture);
        return filled;
    }

    public async Task<SurveySaveResult> SaveTranslationsAsync(
        Guid surveyId, string culture, IReadOnlyDictionary<string, string> texts, SurveyViewer viewer,
        CancellationToken ct = default)
    {
        var detail = await GetForEditAsync(surveyId, ct);
        if (detail is null) return new(Error: new("Surveys_PreviewNotFound", "Survey not found."));
        if (string.Equals(culture, detail.Editable.DefaultCulture, StringComparison.OrdinalIgnoreCase))
            return new(Error: new(null, "The default language is edited in the builder, not translated."));

        var input = SurveyTexts.Map(detail.Editable, text =>
        {
            if (!texts.TryGetValue(text.Key, out var posted)) return text.Text;
            var values = new Dictionary<string, string>(text.Text.Values, StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(posted)) values.Remove(culture);
            else values[culture] = posted.Trim();
            return new LocalizedText(values);
        });
        return await UpdateAsync(surveyId, input, viewer, ct, changeSource: $"Translations ({culture})");
    }

    public async Task<SurveySaveResult> SetRankedAvailabilityAsync(
        Guid surveyId,
        Guid questionId,
        IReadOnlyList<string> unavailableValues,
        SurveyViewer viewer,
        CancellationToken ct = default)
    {
        var detail = await GetForEditAsync(surveyId, ct);
        if (detail is null)
            return new(Error: new(null, "Survey not found."));
        if (detail.Status != SurveyStatus.Closed)
            return new(Error: new(null, "Candidate availability can only change after the vote closes."));
        var question = detail.Editable.Questions.FirstOrDefault(candidate => candidate.Id == questionId);
        if (question?.Type != SurveyQuestionType.RankedChoice)
            return new(Error: new(null, "Ranked-choice question not found."));
        var known = question.Options.Select(option => option.Value).ToHashSet(StringComparer.Ordinal);
        var normalized = unavailableValues
            .Where(known.Contains)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var updatedQuestions = detail.Editable.Questions
            .Select(candidate => candidate.Id == questionId
                ? candidate with { RankedUnavailableOptionValues = normalized }
                : candidate)
            .ToList();
        return await UpdateCoreAsync(
            surveyId,
            detail.Editable with { Questions = updatedQuestions },
            viewer,
            allowRankedAvailabilityChanges: true,
            ct);
    }

    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [SurveyResponses] =
                "Partially retained: the invitation is deleted and the response is severed from " +
                "the person (UserId and InvitationId dropped, Anonymity forced to Anonymous), but " +
                "the answers themselves survive as an anonymous data point in the survey's " +
                "results — GDPR Art. 17(3)(b). They are no longer attributable to anyone.",
            [AuthoredSurveys] =
                "Partially retained: the authorship link is dropped and any rejection note " +
                "deleted, but the survey and its questions survive as the association's own " +
                "record of what it asked — GDPR Art. 17(3)(b).",
            [SurveyInvitations] =
                "Erased: AnonymizeResponsesForUserAsync deletes the person's invitation rows " +
                "outright, so nothing of this section's record that they were asked survives."
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    /// <summary>
    /// The identity link is dropped and the response demoted to Anonymous — the
    /// answers survive as anonymous research data that is no longer personal data.
    /// </summary>
    public async Task EraseForUserAsync(Guid userId, CancellationToken ct)
    {
        await repo.AnonymizeResponsesForUserAsync(userId, ct);
        await repo.ClearAuthorshipForUserAsync(userId, ct);
    }

    /// <summary>
    /// Account merge: authorship follows the survivor. Responses and invitations retain
    /// their original account IDs; GDPR export follows the identity chain, and the deletion
    /// pipeline erases each account in that chain.
    /// </summary>
    public Task ReassignAsync(
        Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct)
        => repo.ReassignAuthorshipAsync(mergedFromUserId, mergedToUserId, now, ct);

    public async Task<SurveyReviewResult> OpenAsync(Guid surveyId, Guid actorUserId, CancellationToken ct = default)
    {
        var survey = await repo.GetByIdAsync(surveyId, ct);
        if (survey is null)
            return new(Refusal: "Survey not found.");
        var now = clock.GetCurrentInstant();
        var status = SurveyWizardFlow.EffectiveStatus(survey.Status, survey.ClosesAt, now);
        if (status == SurveyStatus.Open) return new();
        // A submission pending approval can only become Open via ApproveAsync — that is
        // the one step that also sends invitations and records the approval (Workgroups §11).
        if (status == SurveyStatus.PendingApproval)
            return new(Refusal: "A survey pending approval must be approved or rejected, not opened directly.");
        if (status == SurveyStatus.Closed && survey.IsAsociadoVote == true)
            return new(Refusal: "A closed Asociado vote cannot be reopened.");

        // The end date is what closes a survey, so a reopened survey loses one that has passed.
        var closesAt = survey.ClosesAt is { } until && now > until ? null : survey.ClosesAt;
        await repo.SetStatusAsync(surveyId, SurveyStatus.Open, closesAt, now, ct);
        await auditLog.LogAsync(SurveysAuditActions.SurveyOpened, SurveysAuditSubjectTypes.Survey, surveyId, "Opened survey", actorUserId);
        return new();
    }

    public async Task<SurveyReviewResult> CloseAsync(Guid surveyId, Guid actorUserId, CancellationToken ct = default)
    {
        var survey = await repo.GetByIdAsync(surveyId, ct);
        if (survey is null)
            return new(Refusal: "Survey not found.");
        var status = survey.Status;
        if (status == SurveyStatus.Closed) return new();
        // Closing a pending submission would walk it out of the approval gate: Closed reopens
        // through OpenAsync, so PendingApproval → Closed → Open would reach Open with no approval
        // recorded and no invitations sent. Approve or reject it instead.
        if (status == SurveyStatus.PendingApproval)
            return new(Refusal: "A survey pending approval must be approved or rejected, not closed.");

        // Closing sets the end date to now; one that has already passed is when it closed, so it stays.
        var now = clock.GetCurrentInstant();
        var closesAt = survey.ClosesAt is { } until && now > until ? until : now;
        await repo.SetStatusAsync(surveyId, SurveyStatus.Closed, closesAt, now, ct);
        await auditLog.LogAsync(SurveysAuditActions.SurveyClosed, SurveysAuditSubjectTypes.Survey, surveyId, "Closed survey", actorUserId);
        return new();
    }

    public async Task<SurveySubmitResult> SubmitForApprovalAsync(Guid surveyId, Guid actorUserId, CancellationToken ct = default)
    {
        var survey = await repo.GetByIdAsync(surveyId, ct);
        if (survey is null)
            return new SurveySubmitResult(false, "Surveys_PreviewNotFound");
        if (!await access.CanRunAsync(actorUserId, survey.CreatedByUserId, survey.OwnerId, ct))
            return new SurveySubmitResult(false, "Surveys_SubmitNotAuthor");
        if (survey.Status != SurveyStatus.Draft)
            return new SurveySubmitResult(false, "Surveys_SubmitNotDraft");

        var now = clock.GetCurrentInstant();
        await repo.SubmitForApprovalAsync(surveyId, now, ct);
        await auditLog.LogAsync(SurveysAuditActions.SurveySubmittedForApproval, SurveysAuditSubjectTypes.Survey, surveyId,
            $"Submitted survey '{survey.Title.Resolve(survey.DefaultCulture, survey.DefaultCulture)}' for approval", actorUserId);
        return new SurveySubmitResult(true);
    }

    public async Task<SurveyReviewResult> ApproveAsync(Guid surveyId, SurveyViewer viewer, CancellationToken ct = default)
    {
        if (!viewer.ManagesEverySurvey)
            return new(Refusal: "Only Surveys Admin or Admin may approve a survey.");
        var survey = await repo.GetByIdAsync(surveyId, ct);
        if (survey is null)
            return new(Refusal: "Survey not found.");
        if (survey.Status != SurveyStatus.PendingApproval)
            return new(Refusal: "Only a survey pending approval can be approved.");

        // Send validates the audience, and Open is not a state the author can edit out of — so a
        // misconfigured audience has to fail here, before approval is persisted, leaving the
        // survey in the queue where a Surveys Admin can reject it back to the author.
        var audienceError = SurveyDefinitionValidation.AudienceConfigurationError(
            survey.AudienceType, survey.AudienceTeamId, survey.AudienceLoggedInSince, requireAudience: true);
        if (audienceError is not null)
            return new(Refusal: audienceError.DiagnosticMessage);

        // Well-formed is not the same as non-empty: a Team audience whose team has since been
        // deleted passes configuration and resolves to nobody. Resolve here too, so that case
        // also fails in the queue rather than opening a survey that invites no one.
        var recipients = await audience.ResolveRecipientIdsAsync(
            survey.AudienceType!.Value, survey.AudienceTeamId, survey.AudienceLoggedInSince, ct);
        if (recipients.Count == 0)
            return new(Refusal: "This survey's audience resolves to nobody to invite.");

        var now = clock.GetCurrentInstant();
        await repo.ApproveAsync(surveyId, now, ct);
        await auditLog.LogAsync(SurveysAuditActions.SurveyApproved, SurveysAuditSubjectTypes.Survey, surveyId,
            $"Approved survey '{survey.Title.Resolve(survey.DefaultCulture, survey.DefaultCulture)}'; sending invitations",
            viewer.UserId, targetId: survey.CreatedByUserId, targetType: AuditSubjectTypes.User);

        // CancellationToken.None, not ct: approval is persisted, and a request-scoped token firing mid-send would
        // leave the survey Open with a partial invitation set.
        var sent = await invitationDelivery.SendInvitesAsync(surveyId, viewer.UserId, CancellationToken.None);
        return new(Send: sent, Refusal: sent.Refusal);
    }

    public async Task<SurveyReviewResult> RejectAsync(Guid surveyId, SurveyViewer viewer, string note, CancellationToken ct = default)
    {
        if (!viewer.ManagesEverySurvey)
            return new(Refusal: "Only Surveys Admin or Admin may reject a survey.");
        if (string.IsNullOrWhiteSpace(note))
            return new(Refusal: "A rejection note is required.");
        var survey = await repo.GetByIdAsync(surveyId, ct);
        if (survey is null)
            return new(Refusal: "Survey not found.");
        if (survey.Status != SurveyStatus.PendingApproval)
            return new(Refusal: "Only a survey pending approval can be rejected.");

        var now = clock.GetCurrentInstant();
        var trimmedNote = note.Trim();
        if (trimmedNote.Length > 4000)
            return new(Refusal: "A rejection note must be 4000 characters or fewer.");
        await repo.RejectAsync(surveyId, trimmedNote, now, ct);
        await auditLog.LogAsync(SurveysAuditActions.SurveyRejected, SurveysAuditSubjectTypes.Survey, surveyId,
            $"Rejected survey '{survey.Title.Resolve(survey.DefaultCulture, survey.DefaultCulture)}': {trimmedNote}",
            viewer.UserId, targetId: survey.CreatedByUserId, targetType: AuditSubjectTypes.User);
        return new();
    }

    public async Task<IReadOnlyList<SurveyAdminSummary>> GetAdminSummariesAsync(SurveyViewer viewer, CancellationToken ct = default)
    {
        var surveys = await repo.GetAllSummariesAsync(ct);
        var now = clock.GetCurrentInstant();
        var runs = await access.GetGroupsAsync(viewer.UserId, SurveysPermissions.Run, ct);
        var reads = await access.GetGroupsAsync(viewer.UserId, SurveysPermissions.Results, ct);

        var rows = surveys
            .Select(s => (
                Survey: s,
                Status: SurveyWizardFlow.EffectiveStatus(s.Status, s.ClosesAt, now),
                Runs: s.OwnerId is { } runGroup ? runs.Contains(runGroup) : s.CreatedByUserId == viewer.UserId,
                Reads: s.OwnerId is { } readGroup ? reads.Contains(readGroup) : s.CreatedByUserId == viewer.UserId))
            .Where(row => viewer.SeesEverySurvey
                || row.Runs
                || row.Reads
                || (row.Survey.ShareResults == true && row.Status == SurveyStatus.Closed))
            .ToList();
        if (rows.Count == 0) return [];

        var invited = await repo.GetInvitedCountsBySurveyAsync(ct);
        var responses = await repo.GetResponseCountsBySurveyAsync(ct);
        var groupNames = await access.GetNamesAsync(
            rows.Select(row => row.Survey.OwnerId).OfType<Guid>().Distinct().ToList(), ct);

        return rows.Select(row => new SurveyAdminSummary(
            row.Survey.Id,
            row.Survey.Title.Resolve(row.Survey.DefaultCulture, row.Survey.DefaultCulture),
            row.Status,
            invited.GetValueOrDefault(row.Survey.Id),
            responses.GetValueOrDefault(row.Survey.Id),
            row.Survey.CreatedByUserId,
            row.Survey.RejectionNote,
            row.Survey.AllowAnonymous,
            row.Survey.PublicSlug,
            row.Survey.OwnerId is { } groupId ? groupNames.GetValueOrDefault(groupId) ?? groupId.ToString() : null,
            row.Runs,
            row.Reads,
            row.Survey.ShareResults == true)).ToList();
    }

    public async Task<IReadOnlyList<SurveyMadeForChoice>> GetMadeForChoicesAsync(
        Guid userId, Guid? current, CancellationToken ct = default)
    {
        var ids = (await access.GetGroupsAsync(userId, SurveysPermissions.Run, ct)).ToList();
        if (current is { } currentId && !ids.Contains(currentId)) ids.Add(currentId);
        var groupNames = await access.GetNamesAsync(ids, ct);
        return ids
            .Select(id => new SurveyMadeForChoice(id, groupNames.GetValueOrDefault(id) ?? id.ToString()))
            .OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<SurveyPendingApprovalItem>> GetPendingApprovalQueueAsync(CancellationToken ct = default)
    {
        return (await repo.GetAllSummariesAsync(ct))
            .Where(s => s.Status == SurveyStatus.PendingApproval)
            .Select(s => new SurveyPendingApprovalItem(
                s.Id,
                s.Title.Resolve(s.DefaultCulture, s.DefaultCulture),
                s.CreatedByUserId,
                s.SubmittedAt))
            .ToList();
    }

    public async Task<SurveyOfficialLink?> GetOfficialLinkAsync(
        Guid surveyId,
        Guid userId,
        CancellationToken ct = default)
    {
        var survey = await repo.GetByIdAsync(surveyId, ct);
        if (survey?.Status != SurveyStatus.Open) return null;

        var invitation = (await repo.GetInvitationsAsync(surveyId, ct))
            .FirstOrDefault(candidate => candidate.UserId == userId && !candidate.Completed);
        return LinkFor(survey, invitation);
    }

    public async Task<IReadOnlyList<SurveyToAnswer>> GetUnansweredAsync(
        Guid userId, string culture, CancellationToken ct = default)
    {
        var pending = (await repo.GetInvitationsForUserAsync(userId, ct))
            .Where(invitation => !invitation.Completed)
            .ToList();
        if (pending.Count == 0) return [];

        var now = clock.GetCurrentInstant();
        var surveys = (await repo.GetAllSummariesAsync(ct)).ToDictionary(s => s.Id);
        var result = new List<SurveyToAnswer>();
        foreach (var invitation in pending)
        {
            if (!surveys.TryGetValue(invitation.SurveyId, out var survey)
                || !SurveyWizardFlow.IsAnswerable(survey.Status, survey.OpensAt, survey.ClosesAt, now)
                || LinkFor(survey, invitation) is not { } link)
            {
                continue;
            }

            result.Add(new SurveyToAnswer(survey.Id, survey.Title.Resolve(culture, survey.DefaultCulture), link));
        }

        return result;
    }

    /// <summary>The personal token for an emailed, incomplete invitation; otherwise the public slug, if any.</summary>
    private SurveyOfficialLink? LinkFor(Survey survey, SurveyInvitation? invitation)
    {
        if (invitation is { SentAt: not null, Completed: false })
        {
            return new SurveyOfficialLink(tokenProvider.Create(invitation.Id), null);
        }

        return string.IsNullOrWhiteSpace(survey.PublicSlug)
            ? null
            : new SurveyOfficialLink(null, survey.PublicSlug);
    }
    public async Task<SurveyDetail?> GetForEditAsync(Guid surveyId, CancellationToken ct = default)
    {
        var s = await repo.GetByIdAsync(surveyId, ct);
        if (s is null) return null;
        var status = SurveyWizardFlow.EffectiveStatus(s.Status, s.ClosesAt, clock.GetCurrentInstant());
        return new SurveyDetail(s.Id, status, ToEditInput(s), s.CreatedByUserId, s.RejectionNote);
    }

    private static SurveyEditInput ToEditInput(Survey s) => new(
        s.Title, s.Intro, s.ThankYou, s.InvitationEmailSubject, s.InvitationEmailMessage,
        s.DefaultCulture, s.AllowAnonymous, s.OpensAt, s.ClosesAt,
        s.AudienceType, s.AudienceTeamId, s.AudienceLoggedInSince, s.PublicSlug,
        SurveyQuestionMapping.ToQuestionInputs(s),
        s.IsAsociadoVote == true,
        s.OwnerId,
        s.ShareResults == true);

    internal const string SurveyResponses = "SurveyResponses";
    internal const string AuthoredSurveys = "AuthoredSurveys";
    internal const string SurveyInvitations = "SurveyInvitations";

    /// <summary>
    /// Only Identified responses carry a <c>UserId</c>; for CompletionTracked/Anonymous respondents and the merely
    /// invited, the invitation slice is the record instead. Every slice is always emitted (empty, never null) so the
    /// export keys stay stable.
    /// </summary>
    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        var user = await userService.GetUserInfoAsync(userId, ct);
        var userIds = user?.AllUserIds ?? [userId];
        var responses = new List<SurveyResponse>();
        var invitations = new List<SurveyInvitation>();
        foreach (var id in userIds)
        {
            responses.AddRange(await repo.GetIdentifiedResponsesForUserAsync(id, ct));
            invitations.AddRange(await repo.GetInvitationsForUserAsync(id, ct));
        }

        // Load each distinct survey definition once (few at this scale) to resolve titles, prompts, and labels.
        var definitions = new Dictionary<Guid, Survey>();
        foreach (var surveyId in responses.Select(r => r.SurveyId).Distinct())
        {
            var survey = await repo.GetByIdAsync(surveyId, ct);
            if (survey is not null) definitions[surveyId] = survey;
        }

        var shaped = responses
            .OrderBy(r => r.SubmittedAt)
            .Select(r =>
            {
                definitions.TryGetValue(r.SurveyId, out var survey);
                var culture = string.IsNullOrEmpty(r.Culture)
                    ? survey?.DefaultCulture ?? "en"
                    : r.Culture;

                var answerContext = new SurveyAnswerProjection(survey, culture);

                return new
                {
                    Survey = survey?.Title.Resolve(culture, survey.DefaultCulture) ?? r.SurveyId.ToString(),
                    SubmittedAt = r.SubmittedAt.ToIso8601(),
                    Culture = culture,
                    Answers = r.Answers.Select(a => new
                    {
                        Question = answerContext.PromptFor(a),
                        SelectedLabels = answerContext.ResolveSelectedLabels(a),
                        GridSelections = SurveyAnswerProjection.CopyGridSelections(a),
                        GridSelectionLabels = answerContext.ResolveGridSelections(a),
                        RankedBallot = SurveyAnswerProjection.CopyRankedBallot(a),
                        RankedBallotLabels = answerContext.ResolveRankedBallot(a),
                        a.TextValue,
                        a.RatingValue,
                    }).ToList(),
                };
            })
            .ToList();

        // Authoring is open to any approved human, so a member's own surveys are their
        // personal data too — Drafts nobody else can see included.
        var authored = (await repo.GetSurveysAuthoredByAsync(user?.Id ?? userId, ct))
            .OrderBy(s => s.CreatedAt)
            .Select(s => new
            {
                Survey = s.Title.Resolve(s.DefaultCulture, s.DefaultCulture),
                Status = s.Status.ToString(),
                s.RejectionNote,
                CreatedAt = s.CreatedAt.ToIso8601(),
                QuestionCount = s.Questions.Count
            })
            .ToList();

        // The invitation ledger. Most responses are not Identified, so for someone who was only
        // invited — or who answered under completion tracking — this is the only record of theirs
        // the section holds. The timestamps here are invitation-side and say nothing about when a
        // response arrived, so they do not correlate with an anonymous answer.
        foreach (var surveyId in invitations.Select(i => i.SurveyId).Distinct())
        {
            if (definitions.ContainsKey(surveyId)) continue;
            var survey = await repo.GetByIdAsync(surveyId, ct);
            if (survey is not null) definitions[surveyId] = survey;
        }

        var invited = invitations
            .OrderBy(i => i.CreatedAt)
            .Select(i =>
            {
                definitions.TryGetValue(i.SurveyId, out var survey);
                var culture = survey?.DefaultCulture ?? "en";
                return new
                {
                    Survey = survey?.Title.Resolve(culture, culture) ?? i.SurveyId.ToString(),
                    InvitedAt = i.CreatedAt.ToIso8601(),
                    SentAt = i.SentAt.ToIso8601(),
                    EmailStatus = i.LatestEmailStatus?.ToString(),
                    ReminderSentAt = i.ReminderSentAt.ToIso8601(),
                    i.Started,
                    i.Completed
                };
            })
            .ToList();

        return
        [
            new UserDataSlice(SurveyResponses, shaped),
            new UserDataSlice(AuthoredSurveys, authored),
            new UserDataSlice(SurveyInvitations, invited)
        ];
    }

    public async Task<SurveySaveResult> CreateAsync(SurveyEditInput input, Guid actorUserId, CancellationToken ct = default)
    {
        var error = SurveyDefinitionValidation.AudienceConfigurationError(
            input.AudienceType, input.AudienceTeamId, input.AudienceLoggedInSince, requireAudience: false);
        if (error is not null) return new(Error: error);
        var invitationEmailSubject = NormalizeLocalizedText(input.InvitationEmailSubject);
        var invitationEmailMessage = NormalizeLocalizedText(input.InvitationEmailMessage);
        error = SurveyDefinitionValidation.ValidateInvitationEmailCopy(invitationEmailSubject, invitationEmailMessage);
        if (error is not null) return new(Error: error);
        if (input.MadeForId is { } groupId && !await access.CanRunAsync(actorUserId, actorUserId, groupId, ct))
            return new(Error: MadeForNotMember);
        var now = clock.GetCurrentInstant();
        var surveyId = Guid.NewGuid();
        var (publicSlug, slugError) = SurveyDefinitionValidation.PreparePublicSlugForWrite(input.PublicSlug);
        if (slugError is not null) return new(Error: slugError);
        var (questions, newStoragePaths, questionError) = await PrepareQuestionsAsync(
            surveyId, input, existing: null, allowRankedAvailabilityChanges: false, ct);
        if (questionError is not null) return new(Error: questionError);

        var survey = new Survey
        {
            Id = surveyId,
            Status = SurveyStatus.Draft,
            CreatedByUserId = actorUserId,
            CreatedAt = now,
        };
        ApplyEditableFields(survey, input, questions, invitationEmailSubject, invitationEmailMessage, publicSlug, now);

        try
        {
            await repo.AddAsync(survey, ct);
        }
        catch
        {
            await CleanupFailedInformationImageUploadAsync(surveyId, newStoragePaths);
            throw;
        }
        logger.LogInformation("Survey {SurveyId} created by {UserId}", surveyId, actorUserId);
        await auditLog.LogAsync(SurveysAuditActions.SurveyCreated, SurveysAuditSubjectTypes.Survey, surveyId,
            $"Created survey '{survey.Title.Resolve(survey.DefaultCulture, survey.DefaultCulture)}'", actorUserId);
        return new(surveyId);
    }

    public Task<SurveySaveResult> UpdateAsync(
        Guid surveyId, SurveyEditInput input, SurveyViewer viewer, CancellationToken ct = default, string? changeSource = null)
        => UpdateCoreAsync(surveyId, input, viewer, allowRankedAvailabilityChanges: false, ct, changeSource);

    internal async Task<SurveySaveResult> UpdateCoreAsync(
        Guid surveyId,
        SurveyEditInput input,
        SurveyViewer viewer,
        bool allowRankedAvailabilityChanges,
        CancellationToken ct,
        string? changeSource = null)
    {
        var actorUserId = viewer.UserId;
        var error = SurveyDefinitionValidation.AudienceConfigurationError(
            input.AudienceType, input.AudienceTeamId, input.AudienceLoggedInSince, requireAudience: false);
        if (error is not null) return new(Error: error);
        var invitationEmailSubject = NormalizeLocalizedText(input.InvitationEmailSubject);
        var invitationEmailMessage = NormalizeLocalizedText(input.InvitationEmailMessage);
        error = SurveyDefinitionValidation.ValidateInvitationEmailCopy(invitationEmailSubject, invitationEmailMessage);
        if (error is not null) return new(Error: error);
        var now = clock.GetCurrentInstant();
        var existing = await repo.GetByIdAsync(surveyId, ct);
        if (existing is null) return new(Error: new("Surveys_PreviewNotFound", "Survey not found."));
        // The controller's resource handler says the same thing before rendering a button; this is
        // the enforcing copy, so an edit refused there is refused here too whoever the caller is.
        if (!viewer.ManagesEverySurvey
            && !await access.CanRunAsync(actorUserId, existing.CreatedByUserId, existing.OwnerId, ct))
            return new(Error: new("Surveys_Validation_SaveNotAuthor", "Only the people running the survey may edit it."));
        if (existing.IsAsociadoVote == true
            && existing.Status != SurveyStatus.Draft
            && !allowRankedAvailabilityChanges)
        {
            return new(Error: new("Surveys_Validation_VoteReadOnly",
                "An Asociado vote cannot be edited after it has opened."));
        }
        if (existing.Status != SurveyStatus.Draft
            && (existing.IsAsociadoVote == true) != input.IsAsociadoVote)
        {
            return new(Error: new("Surveys_Validation_VoteModeFrozen",
                "Asociado vote mode cannot change after the survey has opened."));
        }
        if (input.MadeForId != existing.OwnerId)
        {
            if (input.MadeForId is { } groupId)
            {
                if (!await access.CanRunAsync(actorUserId, existing.CreatedByUserId, groupId, ct))
                    return new(Error: MadeForNotMember);
            }
            // Out of the group, the survey would belong to whoever made it, who may be someone else.
            else if (!viewer.ManagesEverySurvey)
                return new(Error: new("Surveys_Validation_MadeForRemove",
                    "Only a Surveys Admin may take a survey out of its work group."));
        }
        // People answered under the sharing they were shown, so it is fixed once the survey leaves Draft.
        if (existing.Status != SurveyStatus.Draft)
            input = input with { ShareResults = existing.ShareResults == true };
        input = SurveyTexts.DropStaleTranslations(ToEditInput(existing), input);
        invitationEmailSubject = NormalizeLocalizedText(input.InvitationEmailSubject);
        invitationEmailMessage = NormalizeLocalizedText(input.InvitationEmailMessage);
        var (publicSlug, slugError) = SurveyDefinitionValidation.PreparePublicSlugForWrite(input.PublicSlug);
        if (slugError is not null) return new(Error: slugError);
        var (questions, newStoragePaths, questionError) = await PrepareQuestionsAsync(
            surveyId, input, existing, allowRankedAvailabilityChanges, ct);
        if (questionError is not null) return new(Error: questionError);

        var survey = new Survey { Id = surveyId };
        ApplyEditableFields(survey, input, questions, invitationEmailSubject, invitationEmailMessage, publicSlug, now);

        // Diffed against the no-tracking snapshot so the audit trail names what changed.
        var changeSummary = SurveyChangeDescription.DescribeSurveyChanges(existing, survey);
        if (changeSource is not null)
            changeSummary = $"{changeSource}: {changeSummary}";
        try
        {
            await repo.UpdateAsync(survey, ct);
        }
        catch
        {
            await CleanupFailedInformationImageUploadAsync(surveyId, newStoragePaths);
            throw;
        }
        await auditLog.LogAsync(SurveysAuditActions.SurveyUpdated, SurveysAuditSubjectTypes.Survey, surveyId, changeSummary, actorUserId);
        return new(surveyId);
    }

    private async Task<(List<SurveyQuestion> Questions, IReadOnlyList<string> NewStoragePaths, SurveyAuthoringError? Error)>
        PrepareQuestionsAsync(
            Guid surveyId, SurveyEditInput input, Survey? existing, bool allowRankedAvailabilityChanges, CancellationToken ct)
    {
        var prepared = await PrepareAsync(surveyId, input, existing, ct);
        if (prepared.Error is not null) return ([], [], prepared.Error);
        try
        {
            var questions = SurveyQuestionMapping.MapQuestions(surveyId, prepared.Input);
            if (existing is not null && !allowRankedAvailabilityChanges)
            {
                var existingById = existing.Questions.ToDictionary(question => question.Id);
                foreach (var question in questions.Where(question => question.Type == SurveyQuestionType.RankedChoice))
                {
                    if (existingById.TryGetValue(question.Id, out var persisted))
                    {
                        question.RankedUnavailableOptionValues =
                            persisted.RankedUnavailableOptionValues?.ToList();
                    }
                }
            }
            var error = SurveyDefinitionValidation.Validate(questions, input);
            if (error is null && existing is not null && await repo.HasSavedAnswersAsync(surveyId, ct))
                error = SurveyDefinitionValidation.ValidateRankedDefinitionFrozen(existing.Questions, questions);
            if (error is null) return (questions, prepared.NewStoragePaths, null);

            await DeleteBestEffortAsync(prepared.NewStoragePaths, CancellationToken.None);
            return ([], [], error);
        }
        catch
        {
            await DeleteBestEffortAsync(prepared.NewStoragePaths, CancellationToken.None);
            throw;
        }
    }

    private static void ApplyEditableFields(
        Survey survey, SurveyEditInput input, List<SurveyQuestion> questions,
        LocalizedText invitationEmailSubject, LocalizedText invitationEmailMessage, string? publicSlug, Instant now)
    {
        survey.Title = input.Title;
        survey.Intro = input.Intro;
        survey.ThankYou = input.ThankYou;
        survey.InvitationEmailSubject = invitationEmailSubject;
        survey.InvitationEmailMessage = invitationEmailMessage;
        survey.DefaultCulture = input.DefaultCulture;
        survey.AllowAnonymous = input.AllowAnonymous;
        survey.IsAsociadoVote = input.IsAsociadoVote;
        survey.OpensAt = input.OpensAt;
        survey.ClosesAt = input.ClosesAt;
        survey.AudienceType = input.AudienceType;
        survey.AudienceTeamId = input.AudienceTeamId;
        survey.AudienceLoggedInSince = input.AudienceLoggedInSince;
        survey.PublicSlug = publicSlug;
        survey.OwnerKind = input.MadeForId is null ? null : SurveysPermissions.WorkgroupKind;
        survey.OwnerId = input.MadeForId;
        survey.ShareResults = input.ShareResults;
        survey.UpdatedAt = now;
        survey.Questions = questions;
    }

    private static readonly SurveyAuthoringError MadeForNotMember = new("Surveys_Validation_MadeForNotMember",
        "Only a member of the work group may make a survey for it.");

    private static LocalizedText NormalizeLocalizedText(LocalizedText text)
        => new(text.Values.ToDictionary(
            pair => pair.Key,
            pair => pair.Value?.Trim() ?? string.Empty,
            StringComparer.OrdinalIgnoreCase));

    private async Task CleanupFailedInformationImageUploadAsync(
        Guid surveyId, IReadOnlyList<string> newStoragePaths)
    {
        if (newStoragePaths.Count == 0) return;
        try
        {
            // A failed acknowledgement may follow a committed save. Retain any existing
            // survey's image versions, just as successful edits do for other open builders.
            if (await repo.GetByIdAsync(surveyId, CancellationToken.None) is null)
                await DeleteBestEffortAsync(newStoragePaths, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to verify survey {SurveyId} after a failed save; retaining newly uploaded images", surveyId);
        }
    }

    internal const int MaxInformationImages = 5;
    private const int MaxInformationImageFileNameLength = 256;
    private const long MaxInformationImageBytes = 10 * 1024 * 1024;
    private static readonly HashSet<string> AllowedInformationImageContentTypes =
        new(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/png", "image/webp" };
    private static readonly HashSet<string> AllowedInformationImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };

    internal async Task<PreparedInformationImages> PrepareAsync(
        Guid surveyId,
        SurveyEditInput input,
        Survey? existing,
        CancellationToken ct)
    {
        var existingImages = existing?.Questions
            .SelectMany(question => question.InformationImages ?? [])
            .ToDictionary(image => image.Id)
            ?? new Dictionary<Guid, SurveyInformationImage>();
        var newStoragePaths = new List<string>();
        var preparedQuestions = new List<QuestionInput>(input.Questions.Count);

        try
        {
            foreach (var question in input.Questions)
            {
                var questionId = question.Id ?? Guid.NewGuid();
                if (question.Type != SurveyQuestionType.Information)
                {
                    preparedQuestions.Add(question with
                    {
                        Id = questionId,
                        InformationImages = null,
                    });
                    continue;
                }

                var requestedImages = question.InformationImages ?? [];
                if (requestedImages.Count > MaxInformationImages)
                {
                    return await RejectImagesAsync(new("Surveys_Validation_ImagesLimit",
                        $"An Information item can have at most {MaxInformationImages} images.", MaxInformationImages));
                }

                var preparedImages = new List<InformationImageInput>(requestedImages.Count);
                foreach (var requested in requestedImages)
                {
                    if (requested.Upload is { } upload)
                    {
                        var imageError = ValidateInformationImage(upload);
                        if (imageError is not null) return await RejectImagesAsync(imageError);
                        var fileName = DisplayFileName(upload.FileName);
                        // Replacements get a fresh key so a failed database save cannot delete or
                        // overwrite the still-authoritative existing file.
                        var imageId = Guid.NewGuid();
                        var extension = Path.GetExtension(fileName);
                        var storagePath = $"uploads/surveys/{surveyId}/{questionId}/{imageId}{extension}";
                        await fileStorage.SaveAsync(storagePath, upload.Content, ct);
                        newStoragePaths.Add(storagePath);
                        preparedImages.Add(requested with
                        {
                            Id = imageId,
                            StoragePath = storagePath,
                            ContentType = upload.ContentType,
                            FileName = fileName,
                            Upload = null,
                        });
                        continue;
                    }

                    if (requested.Id is { } existingId
                        && existingImages.TryGetValue(existingId, out var persisted))
                    {
                        preparedImages.Add(requested with
                        {
                            StoragePath = persisted.StoragePath,
                            ContentType = persisted.ContentType,
                            FileName = persisted.FileName,
                            Upload = null,
                        });
                        continue;
                    }

                    return await RejectImagesAsync(new("Surveys_Validation_ImageRequired",
                        "Select an image file for every image row. " +
                        "If a previous save failed, select the file again."));
                }

                preparedQuestions.Add(question with
                {
                    Id = questionId,
                    IsRequired = false,
                    RatingMin = null,
                    RatingMax = null,
                    RatingMinLabel = LocalizedText.Empty,
                    RatingMaxLabel = LocalizedText.Empty,
                    Options = [],
                    GridSelectionMode = null,
                    GridRows = null,
                    InformationImages = preparedImages,
                });
            }
        }
        catch
        {
            await DeleteBestEffortAsync(newStoragePaths, CancellationToken.None);
            throw;
        }

        return new PreparedInformationImages(
            input with { Questions = preparedQuestions },
            newStoragePaths);

        async Task<PreparedInformationImages> RejectImagesAsync(SurveyAuthoringError error)
        {
            await DeleteBestEffortAsync(newStoragePaths, CancellationToken.None);
            return new(input, [], error);
        }
    }

    private static SurveyAuthoringError? ValidateInformationImage(SurveyImageUpload upload)
    {
        var fileName = DisplayFileName(upload.FileName);
        if (upload.Length <= 0)
        {
            return new("Surveys_Validation_ImageEmpty", "The selected image is empty.");
        }
        if (!AllowedInformationImageContentTypes.Contains(upload.ContentType))
        {
            return new("Surveys_Validation_ImageContentType", "Only JPEG, PNG, and WebP images are allowed.");
        }
        if (upload.Length > MaxInformationImageBytes)
        {
            return new("Surveys_Validation_ImageSize", "Each Information image must be under 10 MB.");
        }
        if (!AllowedInformationImageExtensions.Contains(Path.GetExtension(fileName)))
        {
            return new("Surveys_Validation_ImageExtension", "Image filenames must end in .jpg, .jpeg, .png, or .webp.");
        }
        if (fileName.Length > MaxInformationImageFileNameLength)
        {
            return new("Surveys_Validation_ImageFileNameLength",
                $"Image filename must be {MaxInformationImageFileNameLength} characters or fewer.", MaxInformationImageFileNameLength);
        }

        return null;
    }

    private static string DisplayFileName(string fileName) => fileName.Split('/', '\\').Last();

    internal async Task DeleteBestEffortAsync(
        IEnumerable<string> storagePaths,
        CancellationToken ct)
    {
        foreach (var storagePath in storagePaths.Distinct(StringComparer.Ordinal))
        {
            try
            {
                await fileStorage.DeleteAsync(storagePath, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to delete survey Information image {StoragePath}", storagePath);
            }
        }
    }

    internal sealed record PreparedInformationImages(
        SurveyEditInput Input,
        IReadOnlyList<string> NewStoragePaths,
        SurveyAuthoringError? Error = null);

    internal async Task<(SurveyEditInput Input, int Filled)> FillAsync(
        SurveyEditInput e, IReadOnlyList<string> targetCultures, CancellationToken ct)
    {
        var source = e.DefaultCulture;
        var texts = SurveyTexts.List(e).ToDictionary(
            text => text.Key,
            text => new Dictionary<string, string>(text.Text.Values, StringComparer.OrdinalIgnoreCase),
            StringComparer.Ordinal);

        // One batched call per target culture; only fills blanks — never overwrites authored text.
        var filled = 0;
        foreach (var target in targetCultures.Where(t => !string.Equals(t, source, StringComparison.OrdinalIgnoreCase)))
        {
            var pending = texts.Values.Where(d => HasText(d, source) && !HasText(d, target)).ToList();
            if (pending.Count == 0) continue;

            var translated = await translation.TranslateAsync(
                pending.Select(d => d[source]).ToList(), source, target, ct);
            for (var i = 0; i < pending.Count; i++)
            {
                pending[i][target] = translated[i];
            }

            filled += pending.Count;
        }

        return filled == 0
            ? (e, 0)
            : (SurveyTexts.Map(e, text => new LocalizedText(texts[text.Key])), filled);

        static bool HasText(Dictionary<string, string> values, string culture)
            => values.TryGetValue(culture, out var v) && !string.IsNullOrWhiteSpace(v);
    }
}
