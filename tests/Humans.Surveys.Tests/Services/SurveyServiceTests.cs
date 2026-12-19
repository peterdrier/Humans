using Humans.Base.Constants;
using Humans.Auth.Contracts;
using Humans.Governance.Contracts;
using Humans.Google.Contracts;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Users.Contracts;
using Humans.Surveys.Data;
using Humans.Shifts.Contracts;
using Humans.Surveys.Services;
using Humans.Teams.Contracts;
using Humans.Tickets.Contracts;
using Humans.Base.Enums;
using Humans.Base.Interfaces;
using Humans.Surveys.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;
using Humans.Surveys.Contracts;
using Humans.Permissions.Contracts;
using Humans.Base.Authorization;
using Humans.Surveys.Tests.Infrastructure;

namespace Humans.Surveys.Tests.Services;

public class SurveyServiceTests
{
    private readonly ISurveyRepository _repo = Substitute.For<ISurveyRepository>();

    /// <summary>The authored-surveys export query answers empty unless a test says otherwise.</summary>
    private void NoAuthoredSurveys(Guid userId) =>
        _repo.GetSurveysAuthoredByAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<Survey>());
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 6, 4, 12, 0));
    private readonly ITeamService _teamService = Substitute.For<ITeamService>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly IGovernanceService _governance = Substitute.For<IGovernanceService>();
    private readonly Dictionary<Guid, MembershipTier> _tiers = [];
    private readonly ITicketService _ticketService = Substitute.For<ITicketService>();
    private readonly IShiftView _shiftView = Substitute.For<IShiftView>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IEmailService _emailService = Substitute.For<IEmailService>();
    // SurveysEmails is sealed with no interface, so the assertions below read the
    // EmailMessage it built off IEmailService.SendAsync rather than mocking the builder.
    private readonly SurveysEmails _emailMessages = TestSurveysEmails.Create();
    private readonly ISurveyInviteTokenProvider _tokenProvider = Substitute.For<ISurveyInviteTokenProvider>();
    private readonly IGoogleTranslationService _translation = Substitute.For<IGoogleTranslationService>();
    private readonly IFileStorage _fileStorage = Substitute.For<IFileStorage>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly IUserService _callerUsers = Substitute.For<IUserService>();
    private readonly HashSet<Guid> _managers = [];
    private readonly HashSet<Guid> _seers = [];

    public SurveyServiceTests()
    {
        _callerUsers.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<UserInfo?>(UserFixtures.MakeUserInfo(call.Arg<Guid>())));
        _roles.HasActiveRoleAsync(Arg.Any<Guid>(), SurveysRoles.SurveysAdmin, Arg.Any<CancellationToken>())
            .Returns(call => _managers.Contains(call.Arg<Guid>()));
        _roles.IsUserBoardMemberAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => _seers.Contains(call.Arg<Guid>()));
        // A Surveys Admin by default, so the caller's rights never shadow what a test is pinning.
        ActAs(Guid.NewGuid());
        _governance.GetMembershipTierAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => _tiers.GetValueOrDefault(call.Arg<Guid>(), MembershipTier.Volunteer));
        _governance.GetMembershipTiersAsync(Arg.Any<CancellationToken>())
            .Returns(_ => new Dictionary<Guid, MembershipTier>(_tiers));
        _repo.GetInvitationsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _repo.GetInvitationsForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([]);
    }

    private SurveyService CreateService(ILogger<SurveyService>? logger = null, ISurveyRepository? repository = null)
    {
        var ownerRepo = repository ?? _repo;
        var ownerLogger = logger ?? NullLogger<SurveyService>.Instance;
        var audience = CreateAudience();
        return new SurveyService(ownerRepo, _audit, _clock, ownerLogger, _userService, audience,
            CreateInvitationDelivery(ownerRepo, audience), _tokenProvider, _translation, _fileStorage,
            NewCaller());
    }

    private SurveyResponseService CreateResponses(
        ILogger<SurveyResponseService>? logger = null, ISurveyRepository? repository = null)
    {
        var ownerRepo = repository ?? _repo;
        return new SurveyResponseService(ownerRepo, CreateService(repository: ownerRepo), CreateAudience(), _tokenProvider,
            _userService, _clock, logger ?? NullLogger<SurveyResponseService>.Instance);
    }

    private SurveyInvitationDelivery CreateInvitations(ILogger<SurveyAudience>? audienceLogger = null, ISurveyRepository? repository = null) =>
        CreateInvitationDelivery(repository ?? _repo, CreateAudience(audienceLogger));

    private SurveyResultsService CreateResults(ISurveyRepository? repository = null)
    {
        var ownerRepo = repository ?? _repo;
        return new SurveyResultsService(ownerRepo, CreateService(repository: ownerRepo), _audit, _userService, NewCaller(), _clock);
    }

    private SurveyAudience CreateAudience(ILogger<SurveyAudience>? logger = null) =>
        new(_teamService, _userService, _governance, _ticketService, _shiftView, _roles, logger ?? NullLogger<SurveyAudience>.Instance);

    private SurveyInvitationDelivery CreateInvitationDelivery(ISurveyRepository repository, SurveyAudience audience) =>
        new(repository, _audit, _clock, _userService, _emailService,
            _emailMessages, _tokenProvider, audience, NewCaller(), NullLogger<SurveyInvitationDelivery>.Instance);

    private SurveyInvitationDelivery CreateReminderSender() => CreateInvitationDelivery(_repo, CreateAudience());

    private SurveysCaller NewCaller() => new(_caller, _callerUsers, _roles, _permissions, []);

    /// <summary>Signs <paramref name="userId"/> in; a Surveys Admin unless <paramref name="manages"/> says not.</summary>
    private void ActAs(Guid userId, bool manages = true, bool sees = true)
    {
        _caller.AsUser(userId);
        _managers.Clear();
        _seers.Clear();
        if (manages) _managers.Add(userId);
        if (sees) _seers.Add(userId);
    }

    private static LocalizedText L(string en) => new(new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = en });

    private static OptionInput Opt(string value, string label, int order) => new(null, order, value, L(label));

    private static QuestionInput Q(string prompt, SurveyQuestionType type, int page, int order, params OptionInput[] opts) =>
        new(null, page, order, type, L(prompt), LocalizedText.Empty, false, null, null, LocalizedText.Empty, LocalizedText.Empty, null, [.. opts]);

    private static QuestionInput GridInput(
        Guid? id = null,
        int page = 1,
        int order = 1,
        GridSelectionMode? mode = GridSelectionMode.Single,
        IReadOnlyList<OptionInput>? columns = null,
        IReadOnlyList<SurveyGridRow>? rows = null) =>
        new(
            id, page, order, SurveyQuestionType.Grid, L("Availability"), LocalizedText.Empty,
            false, null, null, LocalizedText.Empty, LocalizedText.Empty, null,
            columns ?? [Opt("morning", "Morning", 1), Opt("afternoon", "Afternoon", 2)],
            mode,
            rows ?? [new SurveyGridRow("monday", L("Monday")), new SurveyGridRow("tuesday", L("Tuesday"))]);

    private static QuestionInput RankedInput(
        Guid? id = null,
        bool allowEqualRanks = true,
        bool allowReject = true,
        IReadOnlyList<OptionInput>? options = null) =>
        new(
            id, 1, 1, SurveyQuestionType.RankedChoice, L("Rank dates"), LocalizedText.Empty,
            true, null, null, LocalizedText.Empty, LocalizedText.Empty, null,
            options ?? [Opt("a", "A", 1), Opt("b", "B", 2), Opt("c", "C", 3)],
            RankedSettings: new RankedQuestionSettings(
                allowEqualRanks,
                allowReject,
                RankedVotingMethod.RankedPairs));

    private static SurveyEditInput Input(params QuestionInput[] qs) =>
        new(
            L("Title"), L("Intro"), L("Thanks"),
            LocalizedText.Empty, LocalizedText.Empty,
            "en", false, null, null, null, null, null, null, [.. qs]);

    [HumansFact]
    public async Task CreateAsync_Valid_PersistsDraftWithQuestions()
    {
        Survey? captured = null;
        _repo.When(r => r.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<Survey>());
        var actor = Guid.NewGuid();
        var input = Input(
            Q("Q1", SurveyQuestionType.SingleChoice, 1, 1, Opt("yes", "Yes", 1), Opt("no", "No", 2)),
            Q("Q2", SurveyQuestionType.ShortText, 1, 2));

        ActAs(actor);
        var result = await CreateService().CreateAsync(input);
        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var id = result.SurveyId!.Value;

        id.Should().NotBeEmpty();
        captured.Should().NotBeNull();
        captured!.Status.Should().Be(SurveyStatus.Draft);
        captured.CreatedByUserId.Should().Be(actor);
        captured.CreatedAt.Should().Be(_clock.GetCurrentInstant());
        captured.UpdatedAt.Should().Be(_clock.GetCurrentInstant());
        captured.Questions.Should().HaveCount(2);

        var q1 = captured.Questions.Single(q => string.Equals(q.Prompt.Resolve("en", "en"), "Q1", StringComparison.Ordinal));
        q1.Options.Select(o => o.Value).Should().ContainInOrder("yes", "no");
        q1.Options.Should().OnlyContain(o => o.QuestionId == q1.Id);

        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyCreated, "Survey", id, Arg.Any<string>(), actor);
    }

    [HumansFact]
    public async Task CreateAsync_InvitationCopy_IsTrimmed()
    {
        Survey? captured = null;
        _repo.When(r => r.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<Survey>());
        var input = Input() with
        {
            InvitationEmailSubject = L("  Help choose our dates  "),
            InvitationEmailMessage = L("  Tell us what works.  "),
        };

        await CreateService().CreateAsync(
            input);

        captured!.InvitationEmailSubject.Resolve("en", "en").Should().Be("Help choose our dates");
        captured.InvitationEmailMessage.Resolve("en", "en").Should().Be("Tell us what works.");
    }

    [HumansFact]
    public async Task CreateAsync_BadInvitationSubject_IsRejected()
    {
        var multiline = Input() with { InvitationEmailSubject = L("First\nSecond") };
        var overlong = Input() with { InvitationEmailSubject = L(new string('x', 201)) };

        var multilineAct = async () => await CreateService().CreateAsync(
            multiline);
        var overlongAct = async () => await CreateService().CreateAsync(
            overlong);

        var multilineResult = await multilineAct();
        multilineResult.Succeeded.Should().BeFalse();
        multilineResult.Error!.Key.Should().Be("Surveys_Validation_SubjectSingleLine");
        multilineResult.Error.Args.Should().Equal("en");
        var overlongResult = await overlongAct();
        overlongResult.Succeeded.Should().BeFalse();
        overlongResult.Error!.Key.Should().Be("Surveys_Validation_SubjectLength");
        overlongResult.Error.Args.Should().Equal(200, "en");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_OverlongInvitationMessage_IsRejected()
    {
        var input = Input() with
        {
            InvitationEmailMessage = L(new string('x', 4001)),
        };

        var act = async () => await CreateService().CreateAsync(
            input);

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_MessageLength");
        result.Error.DiagnosticMessage.Should().Match("*4000 characters or fewer*");
        result.Error.Args.Should().Equal(4000, "en");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    public enum InvitationDeliveryFailure { EnqueueAcknowledgement, StatusMarker }

    [HumansTheory]
    [InlineData(InvitationDeliveryFailure.EnqueueAcknowledgement)]
    [InlineData(InvitationDeliveryFailure.StatusMarker)]
    public async Task SendInvitesAsync_Retry_ReusesDelivery(InvitationDeliveryFailure failureStage)
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        var invitation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            CreatedAt = _clock.GetCurrentInstant(),
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>()).Returns([invitation]);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(TeamWith(teamId, userId));
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>
            {
                [userId] = UserInfoWithName(userId, string.Empty, string.Empty).WithEmail("human@example.org"),
            }));
        _tokenProvider.Create(invitation.Id).Returns("token");
        var deliveries = new Dictionary<Guid, EmailMessage>();
        var attempts = new List<EmailMessage>();
        var failed = false;
        _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var message = call.Arg<EmailMessage>();
            attempts.Add(message);
            // Email's persisted-enqueue contract: only an explicit delivery id is idempotent.
            deliveries.TryAdd(message.DeliveryId ?? Guid.NewGuid(), message);
            if (!failed && failureStage == InvitationDeliveryFailure.EnqueueAcknowledgement)
            {
                failed = true;
                throw new IOException("Enqueue acknowledgement lost");
            }
            return Task.CompletedTask;
        });
        _repo.UpdateInvitationStatusAsync(invitation.Id, Arg.Any<EmailOutboxStatus>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var status = call.Arg<EmailOutboxStatus>();
                if (!failed && status == EmailOutboxStatus.Queued && failureStage == InvitationDeliveryFailure.StatusMarker)
                {
                    failed = true;
                    throw new IOException("Invitation status save failed");
                }
                if (status == EmailOutboxStatus.Queued) invitation.SentAt = call.Arg<Instant>();
                invitation.LatestEmailStatus = status;
                return Task.CompletedTask;
            });
        var invitations = CreateInvitations();

        (await invitations.SendInvitesAsync(survey.Id)).Failed.Should().Be(1);
        invitation.SentAt.Should().BeNull();
        (await invitations.SendInvitesAsync(survey.Id)).EmailsQueued.Should().Be(1);

        attempts.Should().HaveCount(2);
        attempts[0].DeliveryId.Should().NotBeNull();
        attempts[1].DeliveryId.Should().Be(attempts[0].DeliveryId);
        attempts[0].DeliveryId.Should().NotBe(invitation.Id);
        deliveries.Should().ContainSingle();
        invitation.SentAt.Should().NotBeNull();
        (await invitations.SendInvitesAsync(survey.Id)).InvitationsProcessed.Should().Be(0);
        attempts.Should().HaveCount(2);

        invitation.SentAt = _clock.GetCurrentInstant() - Duration.FromDays(8);
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>()).Returns([invitation]);
        (await CreateReminderSender().SendDueRemindersAsync()).Should().Be(1);

        deliveries.Should().HaveCount(2);
        deliveries[invitation.Id].TemplateName.Should().Be("survey_reminder");
    }

    [HumansTheory]
    [InlineData(SurveyQuestionType.SingleChoice, false, 100)]
    [InlineData(SurveyQuestionType.SingleChoice, false, 101)]
    [InlineData(SurveyQuestionType.MultiChoice, false, 100)]
    [InlineData(SurveyQuestionType.MultiChoice, false, 101)]
    [InlineData(SurveyQuestionType.Grid, false, 100)]
    [InlineData(SurveyQuestionType.Grid, false, 101)]
    [InlineData(SurveyQuestionType.RankedChoice, false, 100)]
    [InlineData(SurveyQuestionType.RankedChoice, false, 101)]
    [InlineData(SurveyQuestionType.SingleChoice, true, 100)]
    [InlineData(SurveyQuestionType.SingleChoice, true, 101)]
    public async Task Authoring_OverlongOptionValue_IsRejected(SurveyQuestionType type, bool editing, int length)
    {
        var actor = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Draft, null, null, createdByUserId: actor);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var options = new[] { Opt(new string('x', length), "First", 1), Opt("second", "Second", 2) };
        var question = type switch
        {
            SurveyQuestionType.Grid => GridInput(columns: options),
            SurveyQuestionType.RankedChoice => RankedInput(options: options),
            _ => Q("Choose", type, 1, 1, options),
        };
        var service = CreateService();

        ActAs(actor, manages: false, sees: false);
        var result = editing
            ? await service.UpdateAsync(survey.Id, Input(question))
            : await service.CreateAsync(Input(question));

        if (length > 100)
        {
            result.Succeeded.Should().BeFalse();
            result.Error!.Key.Should().Be("Surveys_Validation_OptionValueLength");
            result.Error.Args.Should().Equal(100);
            await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
            await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
            _audit.ReceivedCalls().Should().BeEmpty();
        }
        else
        {
            result.Succeeded.Should().BeTrue();
            if (editing)
                await _repo.Received(1).UpdateAsync(Arg.Is<Survey>(s => s.Questions.Single().Options.First().Value.Length == 100), Arg.Any<CancellationToken>());
            else
                await _repo.Received(1).AddAsync(Arg.Is<Survey>(s => s.Questions.Single().Options.First().Value.Length == 100), Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(SurveyQuestionType.SingleChoice, false, "Empty")]
    [InlineData(SurveyQuestionType.SingleChoice, false, "Blank")]
    [InlineData(SurveyQuestionType.SingleChoice, false, "Unique")]
    [InlineData(SurveyQuestionType.SingleChoice, true, "Empty")]
    [InlineData(SurveyQuestionType.SingleChoice, true, "Blank")]
    [InlineData(SurveyQuestionType.SingleChoice, true, "Unique")]
    [InlineData(SurveyQuestionType.MultiChoice, false, "Empty")]
    [InlineData(SurveyQuestionType.MultiChoice, false, "Blank")]
    [InlineData(SurveyQuestionType.MultiChoice, false, "Unique")]
    [InlineData(SurveyQuestionType.MultiChoice, true, "Empty")]
    [InlineData(SurveyQuestionType.MultiChoice, true, "Blank")]
    [InlineData(SurveyQuestionType.MultiChoice, true, "Unique")]
    public async Task Authoring_AmbiguousChoiceOptions_AreRejected(
        SurveyQuestionType type, bool editing, string defect)
    {
        var actor = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Draft, null, null, createdByUserId: actor);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        OptionInput[] options = defect switch
        {
            "Empty" => [],
            "Blank" => [Opt(" ", "Blank", 1)],
            _ => [Opt("same", "First", 1), Opt("same", "Second", 2)],
        };
        var input = Input(Q("Choose", type, 1, 1, options));
        var service = CreateService();

        ActAs(actor, manages: false, sees: false);
        var result = editing
            ? await service.UpdateAsync(survey.Id, input)
            : await service.CreateAsync(input);

        result.Succeeded.Should().BeFalse();
        result.Error!.Key.Should().Be("Surveys_Validation_ChoiceOption" + defect);
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateAsync_Grid_PersistsConfiguration()
    {
        Survey? captured = null;
        _repo.When(r => r.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<Survey>());

        await CreateService().CreateAsync(
            Input(GridInput(mode: GridSelectionMode.Multiple)));

        var grid = captured!.Questions.Should().ContainSingle().Subject;
        grid.Type.Should().Be(SurveyQuestionType.Grid);
        grid.GridSelectionMode.Should().Be(GridSelectionMode.Multiple);
        grid.GridRows!.Select(row => row.Value).Should().ContainInOrder("monday", "tuesday");
        grid.Options.Select(column => column.Value).Should().ContainInOrder("morning", "afternoon");
    }

    [HumansFact]
    public async Task CreateAsync_InformationImage_IsSaved()
    {
        Survey? captured = null;
        _repo.When(r => r.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
            .Do(call => captured = call.Arg<Survey>());
        var questionId = Guid.NewGuid();
        await using var content = new MemoryStream([1, 2, 3]);
        var information = new QuestionInput(
            questionId, 1, 0, SurveyQuestionType.Information,
            L("Conditions"), L("Use this context before choosing."), true, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, [],
            InformationImages:
            [
                new InformationImageInput(
                    null,
                    L("Fire risk"),
                    L("Fire risk forecast table"),
                    Upload: new SurveyImageUpload(content, "image/png", "C:\\uploads\\fire-risk.png", 3)),
            ]);

        await CreateService().CreateAsync(
            Input(information));

        var saved = captured!.Questions.Should().ContainSingle().Subject;
        saved.Type.Should().Be(SurveyQuestionType.Information);
        saved.IsRequired.Should().BeFalse();
        saved.Options.Should().BeEmpty();
        var image = saved.InformationImages.Should().ContainSingle().Subject;
        image.StoragePath.Should().StartWith($"uploads/surveys/{captured.Id}/{questionId}/");
        image.StoragePath.Should().EndWith(".png");
        image.FileName.Should().Be("fire-risk.png");
        image.Label.Resolve("en", "en").Should().Be("Fire risk");
        await _fileStorage.Received(1).SaveAsync(
            image.StoragePath, content, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Authoring_DuplicateIdentities_AreRejected(bool questions, bool update)
    {
        var repeatedId = Guid.NewGuid();
        var first = questions
            ? Q("First", SurveyQuestionType.ShortText, 1, 0) with { Id = repeatedId }
            : Q("First", SurveyQuestionType.SingleChoice, 1, 0, Opt("a", "A", 0) with { Id = repeatedId });
        var second = questions
            ? Q("Second", SurveyQuestionType.ShortText, 1, 1) with { Id = repeatedId }
            : Q("Second", SurveyQuestionType.SingleChoice, 1, 1, Opt("b", "B", 0) with { Id = repeatedId });
        var input = Input(first, second);
        var existing = SurveyWith(SurveyStatus.Draft, null, null);
        _repo.GetByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);
        var service = CreateService();

        var result = update
            ? await service.UpdateAsync(existing.Id, input)
            : await service.CreateAsync(input);

        result.Succeeded.Should().BeFalse();
        result.Error!.Key.Should().Be("Surveys_Validation_DuplicateItem");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateAsync_RepeatedImageIdentities_AreRejected(bool acrossQuestions)
    {
        var existing = SurveyWith(SurveyStatus.Draft, null, null);
        var questionId = Guid.NewGuid();
        var image = new SurveyInformationImage(Guid.NewGuid(), "uploads/surveys/image.png", "image/png", "image.png", L("Image"), L("Description"));
        existing.Questions = [new SurveyQuestion
        {
            Id = questionId, SurveyId = existing.Id, Type = SurveyQuestionType.Information,
            HelpText = L("Context"), InformationImages = [image],
        }];
        _repo.GetByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);
        var retained = new InformationImageInput(image.Id, image.Label, image.AltText);
        var first = Q("Context", SurveyQuestionType.Information, 1, 0) with
        {
            Id = questionId,
            InformationImages = acrossQuestions ? [retained] : [retained, retained],
        };
        var input = acrossQuestions
            ? Input(first, Q("More context", SurveyQuestionType.Information, 1, 1) with { InformationImages = [retained] })
            : Input(first);

        var result = await CreateService().UpdateAsync(existing.Id, input);

        result.Succeeded.Should().BeFalse();
        result.Error!.Key.Should().Be("Surveys_Validation_DuplicateItem");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _fileStorage.DidNotReceive().DeleteAsync(image.StoragePath, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public async Task Authoring_UncertainCommit_KeepsImages(
        bool editing, bool committed, bool verificationFails)
    {
        var options = TestDbOptions.InMemory<SurveysDbContext>();
        var repository = new SurveyRepository(new TestDbContextFactory<SurveysDbContext>(options));
        var surveyId = Guid.NewGuid();
        if (editing)
        {
            var existing = SurveyWith(SurveyStatus.Draft, null, null);
            surveyId = existing.Id;
            await repository.AddAsync(existing);
        }
        var saveAttempted = false;
        _repo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
            verificationFails && saveAttempted
                ? Task.FromException<Survey?>(new IOException("Verification unavailable"))
                : repository.GetByIdAsync(call.ArgAt<Guid>(0), call.ArgAt<CancellationToken>(1)));
        var failure = new IOException("Save acknowledgement lost");
        _repo.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var survey = call.ArgAt<Survey>(0);
            surveyId = survey.Id;
            saveAttempted = true;
            if (committed) await repository.AddAsync(survey, call.ArgAt<CancellationToken>(1));
            throw failure;
        });
        _repo.UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            saveAttempted = true;
            if (committed) await repository.UpdateAsync(call.ArgAt<Survey>(0), call.ArgAt<CancellationToken>(1));
            throw failure;
        });
        string? storagePath = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call => { storagePath = call.ArgAt<string>(0); return Task.CompletedTask; });
        await using var content = new MemoryStream([1, 2, 3]);
        var information = new QuestionInput(
            Guid.NewGuid(), 1, 0, SurveyQuestionType.Information,
            L("Conditions"), L("Context"), false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, [],
            InformationImages: [new InformationImageInput(null, L("Label"), L("Alt"),
                Upload: new SurveyImageUpload(content, "image/png", "image.png", 3))]);
        var service = CreateService();

        Func<Task> save = editing
            ? async () => { await service.UpdateAsync(surveyId, Input(information)); }
        : async () => { await service.CreateAsync(Input(information)); };

        (await save.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        storagePath.Should().NotBeNull();
        if (committed)
        {
            var saved = await repository.GetByIdAsync(surveyId);
            saved!.Questions.Single().InformationImages!.Single().StoragePath.Should().Be(storagePath);
            await _fileStorage.DidNotReceive().DeleteAsync(storagePath!, Arg.Any<CancellationToken>());
        }
        else
        {
            (await repository.GetByIdAsync(surveyId)).Should().BeNull();
            await _fileStorage.Received(1).DeleteAsync(storagePath!, CancellationToken.None);
        }
    }

    [HumansFact]
    public async Task CreateAsync_OverlongImageFilename_IsRejected()
    {
        await using var content = new MemoryStream([1, 2, 3]);
        var information = new QuestionInput(
            Guid.NewGuid(), 1, 0, SurveyQuestionType.Information,
            L("Conditions"), L("Context"), false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, [],
            InformationImages:
            [
                new InformationImageInput(
                    null, L("Fire risk"), L("Fire risk forecast table"),
                    Upload: new SurveyImageUpload(content, "image/png", new string('a', 253) + ".png", 3)),
            ]);

        var act = () => CreateService().CreateAsync(
            Input(information));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_ImageFileNameLength");
        result.Error.Args.Should().Equal(256);
        await _fileStorage.DidNotReceive().SaveAsync(
            Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_ValidationRefuses_CleansUploadedImages(bool duringPreparation)
    {
        await using var content = new MemoryStream([1, 2, 3]);
        var upload = new SurveyImageUpload(content, "image/png", "image.png", 3);
        var images = new List<InformationImageInput>
        {
            new(null, L("Label"), duringPreparation ? L("Alt") : LocalizedText.Empty, Upload: upload),
        };
        if (duringPreparation) images.Add(new(null, L("Second"), L("Alt")));
        var information = new QuestionInput(
            Guid.NewGuid(), 1, 0, SurveyQuestionType.Information,
            L("Context"), LocalizedText.Empty, false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, [], InformationImages: images);
        string? storedPath = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call => { storedPath = call.Arg<string>(); return Task.CompletedTask; });

        var result = await CreateService().CreateAsync(Input(information));

        result.Succeeded.Should().BeFalse();
        result.Error!.Key.Should().Be(duringPreparation
            ? "Surveys_Validation_ImageRequired" : "Surveys_Validation_InformationAltTextRequired");
        storedPath.Should().NotBeNull();
        await _fileStorage.Received(1).DeleteAsync(storedPath!, CancellationToken.None);
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task UpdateAsync_RemovedImage_IsNotDeleted()
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        var questionId = Guid.NewGuid();
        survey.Questions =
        [
            new SurveyQuestion
            {
                Id = questionId,
                SurveyId = survey.Id,
                PageNumber = 1,
                Type = SurveyQuestionType.Information,
                HelpText = L("Context"),
                InformationImages =
                [
                    new SurveyInformationImage(
                        Guid.NewGuid(),
                        "uploads/surveys/old.png",
                        "image/png",
                        "old.png",
                        L("Old"),
                        L("Old data")),
                ],
            },
        ];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var updated = new QuestionInput(
            questionId, 1, 0, SurveyQuestionType.Information,
            LocalizedText.Empty, L("Updated context"), false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, [],
            InformationImages: []);

        await CreateService().UpdateAsync(
            survey.Id, Input(updated));

        await _repo.Received(1).UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _fileStorage.DidNotReceive().DeleteAsync(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_ImageRowNoUpload_IsRejected()
    {
        var information = new QuestionInput(
            Guid.NewGuid(), 1, 0, SurveyQuestionType.Information,
            L("Conditions"), L("Context"), false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, [],
            InformationImages:
            [
                new InformationImageInput(
                    null,
                    L("Fire risk"),
                    L("Fire risk forecast table")),
            ]);

        var act = async () => await CreateService().CreateAsync(
            Input(information));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_ImageRequired");
        result.Error.DiagnosticMessage.Should().Match("*select the file again*");
        await _repo.DidNotReceive().AddAsync(
            Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(null, null)]
    [InlineData(1, 1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public async Task CreateAsync_SingleValueRatingScale_IsAccepted(int? min, int? max)
    {
        var question = Q("Rating", SurveyQuestionType.Rating, 1, 1) with
        {
            RatingMin = min,
            RatingMax = max,
        };

        var result = await CreateService().CreateAsync(
            Input(question));

        result.Succeeded.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData(false, 5, 1)]
    [InlineData(true, 5, 1)]
    [InlineData(false, null, 0)]
    [InlineData(true, null, 0)]
    [InlineData(false, 6, null)]
    [InlineData(true, 6, null)]
    public async Task Authoring_BadRatingBounds_AreRejected(bool editing, int? min, int? max)
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var question = Q("Rating", SurveyQuestionType.Rating, 1, 1) with
        {
            RatingMin = min,
            RatingMax = max,
        };
        var service = CreateService();

        var result = editing
            ? await service.UpdateAsync(survey.Id, Input(question))
            : await service.CreateAsync(Input(question));

        result.Succeeded.Should().BeFalse();
        result.Error!.Key.Should().Be("Surveys_Validation_RatingBounds");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateAsync_GridSixColumns_IsRejected()
    {
        var columns = Enumerable.Range(1, 6)
            .Select(index => Opt($"c{index}", $"Column {index}", index))
            .ToList();

        var act = async () => await CreateService().CreateAsync(
            Input(GridInput(columns: columns)));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_GridColumns");
        result.Error.DiagnosticMessage.Should().Match("*between one and five columns*");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_GridNoRows_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            Input(GridInput(rows: [])));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_GridRows");
        result.Error.DiagnosticMessage.Should().Match("*at least one row*");
    }

    [HumansFact]
    public async Task CreateAsync_GridNoSelectionMode_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            Input(GridInput(mode: null)));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_GridMode");
        result.Error.DiagnosticMessage.Should().Match("*must choose a selection mode*");
    }

    [HumansFact]
    public async Task CreateAsync_GridUndefinedSelectionMode_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            Input(GridInput(mode: (GridSelectionMode)2)));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_GridMode");
        result.Error.DiagnosticMessage.Should().Match("*must choose a selection mode*");
    }

    [HumansFact]
    public async Task CreateAsync_GridBlankRowValue_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            Input(GridInput(rows: [new SurveyGridRow(" ", L("Blank"))])));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_GridRowBlank");
        result.Error.DiagnosticMessage.Should().Match("*row values must not be blank*");
    }

    [HumansFact]
    public async Task CreateAsync_GridDuplicateRows_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            Input(GridInput(rows:
            [
                new SurveyGridRow("monday", L("Monday")),
                new SurveyGridRow("monday", L("Monday again")),
            ])));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_GridRowUnique");
        result.Error.DiagnosticMessage.Should().Match("*row values must be unique*");
    }

    [HumansFact]
    public async Task CreateAsync_GridDuplicateColumns_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            Input(GridInput(columns:
            [
                Opt("morning", "Morning", 1),
                Opt("morning", "Morning again", 2),
            ])));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_GridColumnUnique");
        result.Error.DiagnosticMessage.Should().Match("*column values must be unique*");
    }

    [HumansFact]
    public async Task CreateAsync_GridBranchingSource_IsRejected()
    {
        var gridId = Guid.NewGuid();
        var dependentId = Guid.NewGuid();
        var grid = GridInput(gridId);
        var dependent = new QuestionInput(
            dependentId, 2, 1, SurveyQuestionType.ShortText,
            L("Why?"), LocalizedText.Empty, false, null, null,
            LocalizedText.Empty, LocalizedText.Empty,
            new BranchCondition
            {
                Clauses =
                {
                    new BranchClause
                    {
                        QuestionId = gridId,
                        Operator = BranchOperator.Is,
                        OptionValues = { "morning" },
                    },
                },
            },
            []);

        var act = async () => await CreateService().CreateAsync(
            Input(grid, dependent));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_BranchUnsupportedSource");
        result.Error.DiagnosticMessage.Should().Match("*cannot be branching sources*");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(SurveyQuestionType.RankedChoice)]
    [InlineData(SurveyQuestionType.Information)]
    public async Task CreateAsync_RankedBranchingSource_IsRejected(SurveyQuestionType sourceType)
    {
        var sourceId = Guid.NewGuid();
        var source = sourceType == SurveyQuestionType.RankedChoice
            ? RankedInput(sourceId)
            : new QuestionInput(
                sourceId, 1, 1, SurveyQuestionType.Information,
                L("Context"), L("Read this first."), false, null, null,
                LocalizedText.Empty, LocalizedText.Empty, null, []);
        var dependent = new QuestionInput(
            Guid.NewGuid(), 2, 1, SurveyQuestionType.ShortText,
            L("Why?"), LocalizedText.Empty, false, null, null,
            LocalizedText.Empty, LocalizedText.Empty,
            new BranchCondition
            {
                Clauses = { new BranchClause { QuestionId = sourceId, Operator = BranchOperator.Answered } },
            },
            []);

        var act = async () => await CreateService().CreateAsync(
            Input(source, dependent));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_BranchUnsupportedSource");
        result.Error.DiagnosticMessage.Should().Match("*cannot be branching sources*");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    private static SurveyEditInput InputWithSlug(string? slug) =>
        new(
            L("Title"), L("Intro"), L("Thanks"),
            LocalizedText.Empty, LocalizedText.Empty,
            "en", true, null, null, null, null, null, slug, []);

    private static SurveyEditInput InputWithAudience(
        SurveyAudienceType audience, Guid? teamId = null, Instant? loggedInSince = null) =>
        new(
            L("Title"), L("Intro"), L("Thanks"),
            LocalizedText.Empty, LocalizedText.Empty,
            "en", false, null, null,
            audience, teamId, loggedInSince, null, []);

    /// <summary>Entity matching <see cref="Input"/> field-for-field, so an unchanged update diffs empty.</summary>
    private static Survey ExistingSurveyMatchingInput(Guid id, Guid? createdBy = null) => new()
    {
        Id = id,
        CreatedByUserId = createdBy ?? Guid.Empty,
        Title = L("Title"),
        Intro = L("Intro"),
        ThankYou = L("Thanks"),
        InvitationEmailSubject = LocalizedText.Empty,
        InvitationEmailMessage = LocalizedText.Empty,
        DefaultCulture = "en",
        AllowAnonymous = false,
        Status = SurveyStatus.Draft,
        Questions = [],
    };

    [HumansFact]
    public async Task UpdateAsync_NonAuthor_ReturnsRefusal()
    {
        // The controller's resource handler already says this before rendering a button; the
        // service is the enforcing copy, so a caller that never went through the page is refused too.
        var id = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id, Guid.NewGuid());
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<Survey?>(existing));

        ActAs(Guid.NewGuid(), manages: false, sees: false);
        var act = async () => await CreateService().UpdateAsync(
            id, Input());

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_SaveNotAuthor");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateAsync_Author_EditsOwnSurvey()
    {
        var id = Guid.NewGuid();
        var author = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id, author);
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<Survey?>(existing));

        ActAs(author, manages: false, sees: false);
        await CreateService().UpdateAsync(
            id, Input());

        await _repo.Received(1).UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    private static LocalizedText EnEs(string en, string es)
        => new(new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = en, ["es"] = es });

    [HumansFact]
    public async Task UpdateAsync_DefaultTextChanged_DropsItsTranslations()
    {
        var id = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id);
        existing.Title = EnEs("Title", "Título");
        existing.Intro = EnEs("Intro", "Introducción");
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<Survey?>(existing));
        Survey? saved = null;
        await _repo.UpdateAsync(Arg.Do<Survey>(survey => saved = survey), Arg.Any<CancellationToken>());

        await CreateService().UpdateAsync(id, Input() with
        {
            Title = EnEs("New title", "Título"),
            Intro = EnEs("Intro", "Introducción"),
        });

        saved!.Title.Values.Should().ContainSingle().Which.Value.Should().Be("New title");
        saved.Intro.Values.Should().ContainKey("es");
    }

    [HumansFact]
    public async Task SaveTranslationsAsync_BlankEntry_RemovesTranslation()
    {
        var id = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id);
        existing.Intro = EnEs("Intro", "Introducción");
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<Survey?>(existing));
        Survey? saved = null;
        await _repo.UpdateAsync(Arg.Do<Survey>(survey => saved = survey), Arg.Any<CancellationToken>());

        var result = await CreateService().SaveTranslationsAsync(
            id, "es", new Dictionary<string, string>(StringComparer.Ordinal) { ["title"] = " Título ", ["intro"] = "" });

        result.Succeeded.Should().BeTrue();
        saved!.Title.Values["es"].Should().Be("Título");
        saved.Intro.Values.Should().NotContainKey("es");
    }

    [HumansFact]
    public async Task UpdateAsync_FieldsChanged_AuditNamesThem()
    {
        var id = Guid.NewGuid();
        var actor = Guid.NewGuid();
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Survey?>(ExistingSurveyMatchingInput(id)));
        var input = new SurveyEditInput(
            L("Title"), L("Intro"), L("Thanks"),
            LocalizedText.Empty, LocalizedText.Empty,
            "en", true, null, null, null, null, null, "town-hall",
            [Q("How was it?", SurveyQuestionType.ShortText, page: 1, order: 1)]);

        ActAs(actor);
        await CreateService().UpdateAsync(id, input);

        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyUpdated, "Survey", id,
            Arg.Is<string>(d =>
                d.Contains("anonymous responses enabled") &&
                d.Contains("public slug set") &&
                d.Contains("1 question(s) added")),
            actor);
    }

    [HumansFact]
    public async Task UpdateAsync_RatingLabelEdit_IsAudited()
    {
        var id = Guid.NewGuid();
        var qid = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id);
        existing.Questions =
        [
            new SurveyQuestion
            {
                Id = qid,
                SurveyId = id,
                PageNumber = 1,
                Order = 1,
                Type = SurveyQuestionType.Rating,
                Prompt = L("Rate it"),
                RatingMin = 1,
                RatingMax = 5,
                RatingMinLabel = L("Bad"),
                RatingMaxLabel = L("Great"),
            },
        ];
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Survey?>(existing));
        var input = Input(new QuestionInput(
            qid, 1, 1, SurveyQuestionType.Rating,
            L("Rate it"), LocalizedText.Empty, false, 1, 5,
            L("Poor"), L("Great"), null, []));

        await CreateService().UpdateAsync(id, input);

        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyUpdated, "Survey", id,
            Arg.Is<string>(d => d.Contains("1 question(s) edited")), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task UpdateAsync_GridSelectionModeEdit_IsAudited()
    {
        var id = Guid.NewGuid();
        var qid = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id);
        existing.Questions =
        [
            new SurveyQuestion
            {
                Id = qid,
                SurveyId = id,
                PageNumber = 1,
                Order = 1,
                Type = SurveyQuestionType.Grid,
                Prompt = L("Availability"),
                GridSelectionMode = GridSelectionMode.Single,
                GridRows = [new SurveyGridRow("monday", L("Monday"))],
                Options = [new SurveyQuestionOption { Id = Guid.NewGuid(), Order = 1, Value = "morning", Label = L("Morning") }],
            },
        ];
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Survey?>(existing));
        var input = Input(GridInput(
            qid,
            mode: GridSelectionMode.Multiple,
            columns: [Opt("morning", "Morning", 1)],
            rows: [new SurveyGridRow("monday", L("Monday"))]));

        await CreateService().UpdateAsync(id, input);

        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyUpdated, "Survey", id,
            Arg.Is<string>(d => d.Contains("1 question(s) edited")), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task UpdateAsync_NothingChanged_AuditStaysBare()
    {
        var id = Guid.NewGuid();
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Survey?>(ExistingSurveyMatchingInput(id)));

        await CreateService().UpdateAsync(id, Input());

        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyUpdated, "Survey", id, "Updated survey", Arg.Any<Guid>());
    }

    [HumansTheory]
    [InlineData("admin")]
    [InlineData("Admin")]
    [InlineData("ANSWER")]
    [InlineData(" answer ")]
    public async Task CreateAsync_ReservedSlug_IsRejected(string slug)
    {
        var act = async () => await CreateService().CreateAsync(InputWithSlug(slug));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_SlugReserved");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("admin")]
    [InlineData("Admin")]
    [InlineData("ANSWER")]
    public async Task UpdateAsync_ReservedSlug_IsRejected(string slug)
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var act = async () => await CreateService().UpdateAsync(survey.Id, InputWithSlug(slug));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_SlugReserved");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Authoring_InvalidSlug_UploadsNoImages(bool existing, bool tooLong)
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        await using var content = new MemoryStream([1, 2, 3]);
        var information = new QuestionInput(
            Guid.NewGuid(), 1, 0, SurveyQuestionType.Information,
            L("Conditions"), L("Context"), false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, [],
            InformationImages:
            [new InformationImageInput(null, L("Forecast"), L("Forecast table"),
                Upload: new SurveyImageUpload(content, "image/png", "forecast.png", 3))]);
        var input = Input(information) with { PublicSlug = tooLong ? new string('a', 81) : " Admin " };
        var service = CreateService();
        var result = existing
            ? await service.UpdateAsync(survey.Id, input)
            : await service.CreateAsync(input);

        result.Succeeded.Should().BeFalse();
        result.Error!.Key.Should().Be(tooLong ? "Surveys_Validation_SlugLength" : "Surveys_Validation_SlugReserved");
        result.Error.Args.Should().Equal(tooLong ? [80] : ["admin"]);
        await _fileStorage.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CreateAsync_FreeSlug_IsNormalised(int example)
    {
        Survey? captured = null;
        _repo.When(r => r.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<Survey>());

        var slug = example switch
        {
            1 => new string('A', 80),
            2 => string.Concat(Enumerable.Repeat("🔥", 80)),
            _ => "Summer-Feedback",
        };
        await CreateService().CreateAsync(InputWithSlug($" {slug} "));

        captured.Should().NotBeNull();
        captured!.PublicSlug.Should().Be(slug.ToLowerInvariant());
    }

    [HumansFact]
    public async Task CreateAsync_TeamAudienceNoTeam_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            InputWithAudience(SurveyAudienceType.Team));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Admin_Builder_Error_TeamRequired");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateAsync_LoggedInSinceNoCutoff_IsRejected()
    {
        var act = async () => await CreateService().UpdateAsync(
            Guid.NewGuid(), InputWithAudience(SurveyAudienceType.LoggedInSince));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Admin_Builder_Error_LoggedInSinceRequired");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_UnknownAudience_IsRejected()
    {
        var act = async () => await CreateService().CreateAsync(
            InputWithAudience((SurveyAudienceType)999));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_AudienceUnsupported");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateAsync_ForwardReference_IsRejected()
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var q1Id = Guid.NewGuid();
        var q2Id = Guid.NewGuid();
        // q1 (page 1, order 1) shows-if references q2 (page 1, order 2) → forward reference.
        var q1 = new QuestionInput(q1Id, 1, 1, SurveyQuestionType.SingleChoice, L("Q1"), LocalizedText.Empty, false, null, null,
            LocalizedText.Empty, LocalizedText.Empty,
            new BranchCondition { Combine = BranchCombine.All, Clauses = { new BranchClause { QuestionId = q2Id, Operator = BranchOperator.Is, OptionValues = { "yes" } } } },
            new List<OptionInput> { Opt("yes", "Yes", 1) });
        var q2 = new QuestionInput(q2Id, 1, 2, SurveyQuestionType.SingleChoice, L("Q2"), LocalizedText.Empty, false, null, null,
            LocalizedText.Empty, LocalizedText.Empty, null, new List<OptionInput> { Opt("yes", "Yes", 1) });
        var input = new SurveyEditInput(
            L("T"), L("I"), L("Ty"),
            LocalizedText.Empty, LocalizedText.Empty,
            "en", false, null, null, null, null, null, null,
            new List<QuestionInput> { q1, q2 });

        var act = async () => await CreateService().UpdateAsync(survey.Id, input);

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_BranchEarlier");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task OpenAsync_Draft_BecomesOpen()
    {
        var survey = StoredSurvey(SurveyStatus.Draft);
        var id = survey.Id;

        var result = await CreateService().OpenAsync(id);

        result.Succeeded.Should().BeTrue();
        await _repo.Received(1).SetStatusAsync(id, SurveyStatus.Open, null, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyOpened, "Survey", id, Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task OpenAsync_SurveyMissing_ReturnsRefusal()
    {
        _repo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Survey?)null);

        var result = await CreateService().OpenAsync(Guid.NewGuid());

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("Survey not found.");
    }

    [HumansFact]
    public async Task CloseAsync_Open_SetsEndDateToNow()
    {
        var id = StoredSurvey(SurveyStatus.Open, closesAt: _clock.GetCurrentInstant() + Duration.FromDays(3)).Id;

        var result = await CreateService().CloseAsync(id);

        result.Succeeded.Should().BeTrue();
        var now = _clock.GetCurrentInstant();
        await _repo.Received(1).SetStatusAsync(id, SurveyStatus.Closed, now, now, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyClosed, "Survey", id, Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task CloseAsync_EndDatePassed_KeepsEndDate()
    {
        var ended = _clock.GetCurrentInstant() - Duration.FromDays(1);
        var id = StoredSurvey(SurveyStatus.Open, closesAt: ended).Id;

        await CreateService().CloseAsync(id);

        await _repo.Received(1).SetStatusAsync(id, SurveyStatus.Closed, ended, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task OpenAsync_EndDatePassed_ClearsEndDate()
    {
        var id = StoredSurvey(SurveyStatus.Open, closesAt: _clock.GetCurrentInstant() - Duration.FromDays(1)).Id;

        var result = await CreateService().OpenAsync(id);

        result.Succeeded.Should().BeTrue();
        await _repo.Received(1).SetStatusAsync(id, SurveyStatus.Open, null, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetForEditAsync_EndDatePassed_ShowsClosed()
    {
        var survey = StoredSurvey(SurveyStatus.Open, closesAt: _clock.GetCurrentInstant() - Duration.FromDays(1));

        var detail = await CreateService().GetForEditAsync(survey.Id);

        detail!.Status.Should().Be(SurveyStatus.Closed);
    }

    [HumansFact]
    public async Task CreateAsync_GroupNotMine_ReturnsRefusal()
    {
        var result = await CreateService().CreateAsync(Input() with { MadeForId = Guid.NewGuid() });

        result.Error!.Key.Should().Be("Surveys_Validation_MadeForNotMember");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_GroupViewer_ReturnsRefusal()
    {
        var member = Guid.NewGuid();
        var group = Guid.NewGuid();
        ViewsGroup(member, group);

        ActAs(member, manages: false, sees: false);
        var result = await CreateService().CreateAsync(Input() with { MadeForId = group });

        result.Error!.Key.Should().Be("Surveys_Validation_MadeForNotMember");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateAsync_GroupViewer_ReturnsRefusal()
    {
        var id = Guid.NewGuid();
        var group = Guid.NewGuid();
        var member = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id, Guid.NewGuid());
        existing.OwnerKind = SurveysPermissions.WorkgroupKind;
        existing.OwnerId = group;
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(existing);
        ViewsGroup(member, group);

        ActAs(member, manages: false, sees: false);
        var result = await CreateService().UpdateAsync(id, Input() with { MadeForId = group });

        result.Error!.Key.Should().Be("Surveys_Validation_SaveNotAuthor");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_GroupManager_SavesGroupOwner()
    {
        Survey? captured = null;
        _repo.When(r => r.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>())).Do(ci => captured = ci.Arg<Survey>());
        var actor = Guid.NewGuid();
        var group = Guid.NewGuid();
        RunsGroup(actor, group);

        ActAs(actor);
        var result = await CreateService().CreateAsync(Input() with { MadeForId = group });

        result.Succeeded.Should().BeTrue();
        captured!.OwnerKind.Should().Be(SurveysPermissions.WorkgroupKind);
        captured.OwnerId.Should().Be(group);
    }

    [HumansFact]
    public async Task UpdateAsync_GroupManagerNotMaker_Saves()
    {
        var id = Guid.NewGuid();
        var group = Guid.NewGuid();
        var member = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id, Guid.NewGuid());
        existing.OwnerKind = SurveysPermissions.WorkgroupKind;
        existing.OwnerId = group;
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(existing);
        RunsGroup(member, group);

        ActAs(member, manages: false, sees: false);
        var result = await CreateService().UpdateAsync(
            id, Input() with { MadeForId = group });

        result.Succeeded.Should().BeTrue();
    }

    [HumansFact]
    public async Task UpdateAsync_ManagerClearsGroup_ReturnsRefusal()
    {
        var id = Guid.NewGuid();
        var group = Guid.NewGuid();
        var member = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id, member);
        existing.OwnerKind = SurveysPermissions.WorkgroupKind;
        existing.OwnerId = group;
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(existing);
        RunsGroup(member, group);

        ActAs(member, manages: false, sees: false);
        var result = await CreateService().UpdateAsync(
            id, Input());

        result.Error!.Key.Should().Be("Surveys_Validation_MadeForRemove");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateAsync_ShareResultsOutsideDraft_KeepsStoredValue()
    {
        var id = Guid.NewGuid();
        var existing = ExistingSurveyMatchingInput(id);
        existing.Status = SurveyStatus.Open;
        _repo.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(existing);
        Survey? saved = null;
        _repo.When(r => r.UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>())).Do(ci => saved = ci.Arg<Survey>());

        await CreateService().UpdateAsync(id, Input() with { ShareResults = true });

        saved?.ShareResults.Should().NotBe(true);
        existing.ShareResults.Should().NotBe(true);
    }

    [HumansFact]
    public async Task GetSharedResultsAsync_SharedClosed_DropsWrittenAnswers()
    {
        var choiceId = Guid.NewGuid();
        var textId = Guid.NewGuid();
        var survey = StoredSurvey(SurveyStatus.Closed);
        survey.ShareResults = true;
        var choice = ChoiceQuestion(choiceId, survey.Id, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1), ("no", "No", 2));
        choice.Comment = new SurveyCommentSettings(LocalizedText.Empty, []);
        survey.Questions = new List<SurveyQuestion> { choice, TextQuestion(textId, survey.Id, 2) };
        var answer = ChoiceAnswer(choiceId, "yes");
        answer.TextValue = "my neighbour Sally";
        _repo.GetResponsesForResultsAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(new List<SurveyResponse>
        {
            SubmittedResponse(survey.Id, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, _clock.GetCurrentInstant(),
                null, answer, TextAnswer(textId, "free text")),
        });

        var shared = await CreateResults().GetSharedResultsAsync(survey.Id);

        shared!.IsShared.Should().BeTrue();
        shared.Results.Questions.Should().ContainSingle().Which.QuestionId.Should().Be(choiceId);
        shared.Results.Questions.Single().FreeTextByParentChoice.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetSharedResultsAsync_NotShared_ReturnsNull()
    {
        var survey = StoredSurvey(SurveyStatus.Closed);

        var shared = await CreateResults().GetSharedResultsAsync(survey.Id);

        shared.Should().BeNull();
    }

    private void RunsGroup(Guid userId, Guid groupId) =>
        _permissions.HasAsync(SurveysPermissions.Manage,
                new Owner(SurveysPermissions.WorkgroupKind, groupId), Arg.Any<CancellationToken>())
            .Returns(_ => _caller.UserId == userId);

    private void ViewsGroup(Guid userId, Guid groupId) =>
        _permissions.HasAsync(SurveysPermissions.View,
                new Owner(SurveysPermissions.WorkgroupKind, groupId), Arg.Any<CancellationToken>())
            .Returns(_ => _caller.UserId == userId);

    private Survey StoredSurvey(SurveyStatus status, Instant? closesAt = null, Guid? madeFor = null, Guid? makerId = null)
    {
        var survey = SurveyWith(status, null, null, createdByUserId: makerId);
        survey.ClosesAt = closesAt;
        survey.OwnerId = madeFor;
        survey.OwnerKind = madeFor is null ? null : SurveysPermissions.WorkgroupKind;
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        return survey;
    }

    private void StubTranslationAsMarker() =>
        _translation.TranslateAsync(Arg.Any<IReadOnlyList<string>>(), "en", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<string>>(
                [.. ci.Arg<IReadOnlyList<string>>().Select(t => ci.ArgAt<string>(2) + ":" + t)]));

    [HumansTheory]
    [InlineData("en", "es")]
    [InlineData("EN", "es")]
    [InlineData("en", "ES")]
    public async Task PreFillTranslationsAsync_FilledCultures_AreNotOverwritten(string sourceKey, string targetKey)
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        survey.Title = new LocalizedText(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [sourceKey] = "Hello",
            [targetKey] = "Hola", // authored — must survive untouched
        });
        var questionId = Guid.NewGuid();
        survey.Questions = new List<SurveyQuestion>
        {
            new()
            {
                Id = questionId, SurveyId = survey.Id, PageNumber = 1, Order = 1,
                Type = SurveyQuestionType.SingleChoice, Prompt = L("How was it?"),
                Options = new List<SurveyQuestionOption>
                {
                    new() { Id = Guid.NewGuid(), QuestionId = questionId, Order = 1, Value = "good", Label = L("Good") },
                },
            },
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        Survey? captured = null;
        _repo.When(r => r.UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<Survey>());
        StubTranslationAsMarker();

        // es is missing prompt+label (2); de is missing title+prompt+label (3).
        var filled = await CreateService().PreFillTranslationsAsync(survey.Id, ["en", "es", "de"]);

        filled.Should().Be(5);
        captured.Should().NotBeNull();
        captured!.Title.Values["es"].Should().Be("Hola");
        captured.Title.Values["de"].Should().Be("de:Hello");
        var q = captured.Questions.Single();
        q.Prompt.Values["es"].Should().Be("es:How was it?");
        q.Prompt.Values["de"].Should().Be("de:How was it?");
        q.Options.Single().Label.Values["es"].Should().Be("es:Good");
        // Empty source fields (intro, thank-you, help, rating labels) are not sent for translation.
        captured.Intro.Values.Should().NotContainKey("de");
    }

    [HumansFact]
    public async Task PreFillTranslationsAsync_GridRowLabels_AreIncluded()
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        var questionId = Guid.NewGuid();
        survey.Questions =
        [
            new SurveyQuestion
            {
                Id = questionId,
                SurveyId = survey.Id,
                PageNumber = 1,
                Order = 1,
                Type = SurveyQuestionType.Grid,
                Prompt = L("Availability"),
                GridSelectionMode = GridSelectionMode.Single,
                GridRows = [new SurveyGridRow("monday", L("Monday"))],
                Options =
                [
                    new SurveyQuestionOption
                    {
                        Id = Guid.NewGuid(),
                        QuestionId = questionId,
                        Order = 1,
                        Value = "morning",
                        Label = L("Morning"),
                    },
                ],
            },
        ];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        Survey? captured = null;
        _repo.When(r => r.UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
            .Do(ci => captured = ci.Arg<Survey>());
        StubTranslationAsMarker();

        var filled = await CreateService().PreFillTranslationsAsync(
            survey.Id, ["en", "es"]);

        filled.Should().Be(4); // survey title + question prompt + column label + row label
        captured!.Questions.Single().GridRows!.Single().Label.Values["es"].Should().Be("es:Monday");
    }

    [HumansFact]
    public async Task PreFillTranslationsAsync_NothingMissing_DoesNothing()
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        // Only target is the source culture itself → nothing to fill.
        var filled = await CreateService().PreFillTranslationsAsync(survey.Id, ["en"]);

        filled.Should().Be(0);
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _translation.DidNotReceive().TranslateAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task PreFillTranslationsAsync_InvitationCopy_IsIncluded()
    {
        var survey = SurveyWith(SurveyStatus.Draft, null, null);
        survey.InvitationEmailSubject = L("Choose a date");
        survey.InvitationEmailMessage = L("Tell us what works.");
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        Survey? captured = null;
        _repo.When(r => r.UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<Survey>());
        StubTranslationAsMarker();

        var filled = await CreateService().PreFillTranslationsAsync(
            survey.Id, ["en", "fr"]);

        filled.Should().Be(3); // title + invitation subject + invitation message
        captured!.InvitationEmailSubject.Values["fr"].Should().Be("fr:Choose a date");
        captured.InvitationEmailMessage.Values["fr"].Should().Be("fr:Tell us what works.");
    }

    private static Survey SurveyWith(
        SurveyStatus status,
        SurveyAudienceType? audience,
        Guid? teamId,
        Instant? loggedInSince = null,
        Guid? createdByUserId = null) => new()
        {
            Id = Guid.NewGuid(),
            Title = L("My Survey"),
            DefaultCulture = "en",
            Status = status,
            AudienceType = audience,
            AudienceTeamId = teamId,
            AudienceLoggedInSince = loggedInSince,
            CreatedByUserId = createdByUserId ?? Guid.Empty,
        };

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Audience_Active_UsesAccountState(bool shiftParticipants)
    {
        var active = UserWithLastSignIn(Guid.NewGuid(), null);
        var inactive = Enum.GetValues<UserState>()
            .Where(state => state != UserState.Active)
            .Select(state => UserWithLastSignIn(Guid.NewGuid(), null, state)).ToList();
        inactive.Add(active with { Id = Guid.NewGuid(), IsFake = true });
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>())
            .Returns([active, .. inactive]);
        var requestedShiftIds = new List<Guid>();
        _shiftView.GetUsersAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var ids = call.Arg<IEnumerable<Guid>>().ToList();
                requestedShiftIds.AddRange(ids);
                return ids.ToDictionary(id => id, _ => new ShiftUserSummary([],
                [new ShiftSignupSummary(Guid.NewGuid(), Guid.NewGuid(), null, SignupStatus.Confirmed,
                    "Rota", null, null, Guid.NewGuid(), Guid.NewGuid(),
                    new LocalDate(2026, 7, 1), ShiftPeriod.Event, false,
                    new LocalTime(10, 0), new LocalTime(12, 0), 2, null,
                    Instant.FromUtc(2026, 7, 1, 10, 0), Instant.FromUtc(2026, 7, 1, 12, 0))]));
            });
        var survey = SurveyWith(SurveyStatus.Draft,
            shiftParticipants ? SurveyAudienceType.ShiftParticipants : SurveyAudienceType.AllActiveMembers, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IEnumerable<Guid>>().ToDictionary(id => id,
                id => UserInfoWithName(id, "Human").WithEmail("human@example.org")));

        var count = await CreateInvitations().PreviewAudienceCountAsync(survey.Id);

        count.Should().Be(1);
        if (shiftParticipants) requestedShiftIds.Should().Equal(active.Id);
    }

    private static UserInfo UserWithLastSignIn(Guid id, Instant? lastSignIn, UserState state = UserState.Active) =>
        UserInfo.Create(
            new User { Id = id, PreferredLanguage = "en", LastSignInAt = lastSignIn, State = state },
            [], [], null);

    private UserInfo Asociado(Guid id, MembershipTier tier = MembershipTier.Asociado)
    {
        _tiers[id] = tier;
        var profile = UserFixtures.Profile();
        return new UserInfo(
            Id: id,
            BurnerName: "Voter",
            PreferredLanguage: "en",
            CreatedAt: Instant.MinValue,
            LastSignInAt: null,
            DeletionRequestedAt: null,
            DeletionScheduledFor: null,
            DeletionEligibleAfter: null,
            ContactSource: null,
            ExternalSourceId: null,
            MergedToUserId: null,
            MergedAt: null,
            IdentityEmailColumn: null,
            UserEmails: [],
            ExternalLogins: [],
            Profile: profile)
        {
            State = UserState.Active,
        };
    }

    [HumansFact]
    public async Task DescribeAsync_ParentCoordinator_CountsSubTeamRecipients()
    {
        var ct = TestContext.Current.CancellationToken;
        var (departmentId, teamId) = (Guid.NewGuid(), Guid.NewGuid());
        var (author, boardCoordinator, member) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        TeamMemberInfo Member(Guid userId, TeamMemberRole role) => new(Guid.NewGuid(), userId, "M", null, role, Instant.MinValue);
        var department = TeamWith(departmentId) with { Members = [Member(author, TeamMemberRole.Coordinator)] };
        var team = TeamWith(teamId) with
        {
            ParentTeamId = departmentId,
            Members = [Member(boardCoordinator, TeamMemberRole.Coordinator), Member(member, TeamMemberRole.Member)],
        };
        _teamService.GetTeamAsync(teamId, ct).Returns(team);
        _teamService.GetTeamsAsync(ct).Returns(new Dictionary<Guid, TeamInfo> { [departmentId] = department, [teamId] = team });
        _roles.GetActiveUserIdsInRoleAsync(RoleNames.Board, ct).Returns([boardCoordinator]);
        _userService.GetAllUserInfosAsync(ct).Returns([]);

        var facts = await CreateAudience().DescribeAsync(
            Input() with { AudienceType = SurveyAudienceType.Team, AudienceTeamId = teamId }, author, ct);

        facts.RecipientCount.Should().Be(2);
        facts.RecipientsCoordinatedByAuthor.Should().Be(2);
        facts.ReadersWhoCoordinateRecipients.Should().Be(1);
        facts.RecipientsCoordinatedByReaders.Should().Be(2);
    }

    [HumansFact]
    public async Task DescribeAsync_WorkGroupSurvey_CoordinatorsReadNotAuthor()
    {
        var ct = TestContext.Current.CancellationToken;
        _teamService.GetTeamsAsync(ct).Returns(new Dictionary<Guid, TeamInfo>());
        _userService.GetAllUserInfosAsync(ct).Returns([]);

        var facts = await CreateAudience().DescribeAsync(Input() with { MadeForId = Guid.NewGuid() }, Guid.NewGuid(), ct);

        facts.AuthorReadsAfterClose.Should().BeFalse();
        facts.WorkGroupReadsAfterClose.Should().BeTrue();
    }

    private static TeamInfo TeamWith(Guid teamId, params Guid[] memberUserIds) => new(
        teamId, "Team", null, "team",
        IsActive: true, IsSystemTeam: false, SystemTeamType.None, RequiresApproval: false,
        IsPublicPage: false, IsHidden: false, IsPromotedToDirectory: false, Instant.MinValue,
        [.. memberUserIds.Select(u => new TeamMemberInfo(Guid.NewGuid(), u, "M", null, TeamMemberRole.Member, Instant.MinValue))]);

    [HumansTheory]
    [InlineData("missing")]
    [InlineData("deleted")]
    [InlineData("merged")]
    [InlineData("alias")]
    public async Task SendInvitesAsync_UnavailableAudience_SkipsInvitation(string account)
    {
        var requestedId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id).Returns(survey);
        _teamService.GetTeamAsync(teamId).Returns(TeamWith(teamId, requestedId));
        var user = UserInfoWithName(account is "alias" ? Guid.NewGuid() : requestedId, "Human").WithEmail("human@example.org");
        user = account switch
        {
            "deleted" => user with { State = UserState.Deleted },
            "merged" => user with { State = UserState.Merged },
            _ => user,
        };
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(account is "missing" ? new Dictionary<Guid, UserInfo>()
                : new Dictionary<Guid, UserInfo> { [requestedId] = user });
        var invitations = CreateInvitations();

        (await invitations.PreviewAudienceCountAsync(survey.Id)).Should().Be(0);
        var result = await invitations.SendInvitesAsync(survey.Id);

        result.InvitationsProcessed.Should().Be(0);
        result.EmailsQueued.Should().Be(0);
        await _repo.DidNotReceiveWithAnyArgs().AddInvitationAsync(default!);
        _emailService.ReceivedCalls().Should().BeEmpty();
        _tokenProvider.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SendInvitesAsync_AliasAlongsideSurvivor_InvitesLiveIdentityOnce()
    {
        var archivedId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id).Returns(survey);
        _teamService.GetTeamAsync(teamId).Returns(TeamWith(teamId, archivedId, survivorId));
        var user = UserInfoWithName(survivorId, "Human").WithEmail("human@example.org");
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, UserInfo> { [archivedId] = user, [survivorId] = user });
        var invitations = CreateInvitations();

        (await invitations.PreviewAudienceCountAsync(survey.Id)).Should().Be(1);
        var result = await invitations.SendInvitesAsync(survey.Id);

        result.InvitationsProcessed.Should().Be(1);
        await _repo.Received(1).AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == survivorId),
            CancellationToken.None);
        await _repo.DidNotReceive().AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == archivedId),
            Arg.Any<CancellationToken>());
        await _emailService.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.UserId == survivorId), CancellationToken.None);
    }

    [HumansTheory]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public async Task SendDueRemindersAsync_TombstoneRecipient_LeavesReminderUnsent(UserState state)
    {
        var userId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        var invitation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            SentAt = _clock.GetCurrentInstant() - Duration.FromDays(8),
        };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>()).Returns([invitation]);
        _repo.GetByIdAsync(survey.Id).Returns(survey);
        var user = (UserInfoWithName(userId, "Human") with { State = state }).WithEmail("human@example.org");
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, UserInfo> { [userId] = user });

        (await CreateReminderSender().SendDueRemindersAsync()).Should().Be(0);

        _emailService.ReceivedCalls().Should().BeEmpty();
        await _repo.DidNotReceiveWithAnyArgs().SetReminderSentAsync(default, default);
        invitation.ReminderSentAt.Should().BeNull();
    }

    [HumansFact]
    public async Task PreviewAudienceCountAsync_Team_CountsNewMembersOnly()
    {
        var teamId = Guid.NewGuid();
        Guid alreadyInvited = Guid.NewGuid(), newA = Guid.NewGuid(), newB = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Draft, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(TeamWith(teamId, alreadyInvited, newA, newB));
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = survey.Id,
                UserId = alreadyInvited, SentAt = _clock.GetCurrentInstant(), }]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new Dictionary<Guid, UserInfo>
            {
                [newA] = UserInfoWithName(newA, "A").WithEmail("a@example.org"),
                [newB] = UserInfoWithName(newB, "B").WithEmail("b@example.org"),
            }.Where(pair => call.Arg<IEnumerable<Guid>>().Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value));

        var count = await CreateInvitations().PreviewAudienceCountAsync(survey.Id);

        count.Should().Be(2);
    }

    [HumansFact]
    public async Task PreviewAudienceCountAsync_ArchivedIdInvited_SkipsSurvivor()
    {
        // Invitations are never re-pointed on merge. The team lists the survivor's live
        // id; the invitation sits under the archived one. Same human, not a net-new invitee.
        var teamId = Guid.NewGuid();
        Guid archived = Guid.NewGuid(), survivor = Guid.NewGuid(), newA = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Draft, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(TeamWith(teamId, survivor, newA));
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = survey.Id,
                UserId = archived, SentAt = _clock.GetCurrentInstant(), }]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new Dictionary<Guid, UserInfo>
            {
                [archived] = Asociado(survivor),
                [newA] = UserInfoWithName(newA, "New").WithEmail("new@example.org"),
            }.Where(pair => call.Arg<IEnumerable<Guid>>().Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value));

        var count = await CreateInvitations().PreviewAudienceCountAsync(survey.Id);

        count.Should().Be(1);
    }

    [HumansFact]
    public async Task PreviewAudienceCountAsync_UnknownAudienceType_ReturnsZero()
    {
        var survey = SurveyWith(SurveyStatus.Draft, (SurveyAudienceType)99, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var logger = new CapturingLogger<SurveyAudience>();

        var count = await CreateInvitations(logger).PreviewAudienceCountAsync(survey.Id);

        count.Should().Be(0);
        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain(nameof(SurveyAudienceType)).And.Contain("99");
    }

    [HumansFact]
    public async Task PreviewAudienceCountAsync_LoggedInSince_CountsFromCutoff()
    {
        var cutoff = Instant.FromUtc(2026, 1, 1, 0, 0);
        var survey = SurveyWith(SurveyStatus.Draft, SurveyAudienceType.LoggedInSince, null, cutoff);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(new List<UserInfo>
        {
            UserWithLastSignIn(Guid.NewGuid(), cutoff - Duration.FromDays(1)),  // before → excluded
            UserWithLastSignIn(Guid.NewGuid(), cutoff),                         // exactly at → included
            UserWithLastSignIn(Guid.NewGuid(), cutoff + Duration.FromDays(30)), // after → included
            UserWithLastSignIn(Guid.NewGuid(), null),                           // never logged in → excluded
        });

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IEnumerable<Guid>>().ToDictionary(id => id,
                id => UserInfoWithName(id, "Human").WithEmail("human@example.org")));

        var count = await CreateInvitations().PreviewAudienceCountAsync(survey.Id);

        count.Should().Be(2);
    }

    [HumansFact]
    public async Task PreviewAudienceCountAsync_LoggedInSince_ExcludesWalledAccounts()
    {
        var cutoff = Instant.FromUtc(2026, 1, 1, 0, 0);
        var recentLogin = cutoff + Duration.FromDays(3);
        var survey = SurveyWith(SurveyStatus.Draft, SurveyAudienceType.LoggedInSince, null, cutoff);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(new List<UserInfo>
        {
            UserWithLastSignIn(Guid.NewGuid(), recentLogin),         // included
            UserWithLastSignIn(Guid.NewGuid(), recentLogin, UserState.Bare),           // mid-onboarding → included
            UserWithLastSignIn(Guid.NewGuid(), recentLogin),                           // legacy null state → included
            UserWithLastSignIn(Guid.NewGuid(), recentLogin, UserState.Rejected),       // status wall → excluded
            UserWithLastSignIn(Guid.NewGuid(), recentLogin, UserState.Suspended),      // status wall → excluded
            UserWithLastSignIn(Guid.NewGuid(), recentLogin, UserState.AdminSuspended), // status wall → excluded
        });

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IEnumerable<Guid>>().ToDictionary(id => id,
                id => UserInfoWithName(id, "Human").WithEmail("human@example.org")));

        var count = await CreateInvitations().PreviewAudienceCountAsync(survey.Id);

        count.Should().Be(3);
    }

    [HumansFact]
    public async Task PreviewAudienceCountAsync_LoggedInSinceNoCutoff_ReturnsZero()
    {
        var survey = SurveyWith(SurveyStatus.Draft, SurveyAudienceType.LoggedInSince, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>())
            .Returns(new List<UserInfo> { UserWithLastSignIn(Guid.NewGuid(), Instant.FromUtc(2026, 6, 1, 0, 0)) });

        var count = await CreateInvitations().PreviewAudienceCountAsync(survey.Id);

        count.Should().Be(0);
    }

    [HumansFact]
    public async Task SendInvitesAsync_LoggedInSince_InvitesMatchingUsers()
    {
        var cutoff = Instant.FromUtc(2026, 1, 1, 0, 0);
        Guid recent = Guid.NewGuid(), stale = Guid.NewGuid(), never = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.LoggedInSince, null, cutoff);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(new List<UserInfo>
        {
            UserWithLastSignIn(recent, cutoff + Duration.FromDays(3)),
            UserWithLastSignIn(stale, cutoff - Duration.FromDays(3)),
            UserWithLastSignIn(never, null),
        });

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [recent] = UserInfoWithName(recent, string.Empty, string.Empty).WithEmail("recent@example.org"), [stale] = UserInfoWithName(stale, string.Empty, string.Empty).WithEmail("stale@example.org"), [never] = UserInfoWithName(never, string.Empty, string.Empty).WithEmail("never@example.org") }));

        var result = await CreateInvitations().SendInvitesAsync(survey.Id);

        result.InvitationsProcessed.Should().Be(1);
        result.EmailsQueued.Should().Be(1);
        await _repo.Received(1).AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == recent), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == stale), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == never), Arg.Any<CancellationToken>());
        _tokenProvider.Received(1).Create(Arg.Any<Guid>());
        await _emailService.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendInvitesAsync_ExistingRecipients_AreSkipped()
    {
        var teamId = Guid.NewGuid();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), blank = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(TeamWith(teamId, a, b, c, blank));
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = survey.Id,
                UserId = a, SentAt = _clock.GetCurrentInstant(), }]);

        var users = new Dictionary<Guid, UserInfo>
        {
            [b] = UserInfoWithName(b, string.Empty, string.Empty).WithEmail("b@example.org"),
            [c] = UserInfoWithName(c, string.Empty, string.Empty).WithEmail("c@example.org"),
            [blank] = UserInfoWithName(blank, string.Empty, string.Empty).WithEmail(" \t "),
        };
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                users.Where(kv => call.Arg<IEnumerable<Guid>>().Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value)));

        var result = await CreateInvitations().SendInvitesAsync(survey.Id);

        result.InvitationsProcessed.Should().Be(2);
        result.EmailsQueued.Should().Be(2);
        result.Failed.Should().Be(0);
        await _repo.Received(2).AddInvitationAsync(Arg.Any<SurveyInvitation>(), Arg.Any<CancellationToken>());
        await _repo.Received(1).AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == b), Arg.Any<CancellationToken>());
        await _repo.Received(1).AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == c), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddInvitationAsync(Arg.Is<SurveyInvitation>(i => i.UserId == a), Arg.Any<CancellationToken>());
        await _emailService.Received(2).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyInvitesSent, "Survey", survey.Id, Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task SendInvitesAsync_UnsentPublicParticipation_IsUpgraded()
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        var participation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            SentAt = null,
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(TeamWith(teamId, userId));
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([participation]);

        _userService.GetUserInfosAsync(
                Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [userId] = UserInfoWithName(userId, string.Empty, string.Empty).WithEmail("human@example.org") }));

        var result = await CreateInvitations().SendInvitesAsync(
            survey.Id);

        result.InvitationsProcessed.Should().Be(1);
        await _repo.Received(1).UpdateInvitationStatusAsync(
            participation.Id, EmailOutboxStatus.Queued, _clock.GetCurrentInstant(),
            Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddInvitationAsync(
            Arg.Any<SurveyInvitation>(), Arg.Any<CancellationToken>());
        _tokenProvider.Received(1).Create(participation.Id);
        await _emailService.Received(1).SendAsync(
            Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendInvitesAsync_CompletedPublicParticipant_IsSkipped(bool merged)
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var storedUserId = merged ? Guid.NewGuid() : userId;
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        var participation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = storedUserId,
            SentAt = null,
            Completed = true,
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(TeamWith(teamId, userId));
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([participation]);

        var user = UserInfoWithName(userId, "Completed", "Human").WithEmail("completed@example.org");
        var users = new Dictionary<Guid, UserInfo> { [userId] = user };
        users[storedUserId] = user;
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                users.Where(pair => call.Arg<IEnumerable<Guid>>().Contains(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value)));
        var invitations = CreateInvitations();
        (await invitations.PreviewAudienceCountAsync(survey.Id)).Should().Be(0);

        var result = await invitations.SendInvitesAsync(
            survey.Id);

        result.InvitationsProcessed.Should().Be(0);
        result.EmailsQueued.Should().Be(0);
        await _repo.DidNotReceive().AddInvitationAsync(Arg.Any<SurveyInvitation>(), Arg.Any<CancellationToken>());
        participation.SentAt.Should().BeNull();
        participation.Completed.Should().BeTrue();
        await _repo.DidNotReceive().UpdateInvitationStatusAsync(
            Arg.Any<Guid>(), Arg.Any<EmailOutboxStatus>(), Arg.Any<Instant>(),
            Arg.Any<CancellationToken>());
        await _emailService.DidNotReceive().SendAsync(
            Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendInvitesAsync_Copy_UsesRecipientCulture()
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        survey.Title = new LocalizedText(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = "Availability",
            ["fr"] = "Disponibilités",
        });
        survey.InvitationEmailSubject = new LocalizedText(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = "Choose a date",
            ["fr"] = "Choisissez une date",
        });
        survey.InvitationEmailMessage = new LocalizedText(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = "Tell us what works.",
            ["fr"] = "Dites-nous ce qui vous convient.",
        });
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(TeamWith(teamId, userId));

        _userService.GetUserInfosAsync(
                Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo>
                {
                    [userId] = UserInfoWithName(userId, "Étincelle", "fr").WithEmail("human@example.org"),
                }));

        await CreateInvitations().SendInvitesAsync(
            survey.Id);

        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m =>
                m.TemplateName == "survey_invitation"
                && m.RecipientEmail == "human@example.org"
                && m.RecipientName == "Étincelle"
                // The survey's own French copy, not the standard localized wording.
                && m.Subject == "Choisissez une date"
                && m.HtmlBody.Contains("Dites-nous ce qui vous convient.", StringComparison.Ordinal)
                && m.HtmlBody.Contains("Disponibilit", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendInvitesAsync_OnlyUnrelatedCulture_LeavesCopyBlank()
    {
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        survey.InvitationEmailSubject = new LocalizedText(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = string.Empty,
            ["es"] = "Elige una fecha",
        });
        survey.InvitationEmailMessage = new LocalizedText(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = string.Empty,
            ["es"] = "Dinos qué te conviene.",
        });
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(TeamWith(teamId, userId));

        _userService.GetUserInfosAsync(
                Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo>
                {
                    [userId] = UserInfoWithName(userId, "Étincelle", "fr").WithEmail("human@example.org"),
                }));

        await CreateInvitations().SendInvitesAsync(
            survey.Id);

        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m =>
                m.TemplateName == "survey_invitation"
                && m.RecipientEmail == "human@example.org"
                // Blank custom copy for fr, so the standard localized wording stands.
                && m.Subject.StartsWith("Please complete:", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SendInvitesAsync_UnsentFailures_AreRetried(
        bool existingParticipation, bool preparationFails)
    {
        var options = TestDbOptions.InMemory<SurveysDbContext>();
        await using var db = new SurveysDbContext(options);
        var repo = new SurveyRepository(new TestDbContextFactory<SurveysDbContext>(options));
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        db.Surveys.Add(survey);
        var participationId = Guid.NewGuid();
        if (existingParticipation)
            db.SurveyInvitations.Add(new SurveyInvitation
            {
                Id = participationId,
                SurveyId = survey.Id,
                UserId = userId,
                CreatedAt = _clock.GetCurrentInstant(),
            });
        await db.SaveChangesAsync();
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(TeamWith(teamId, userId));

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo> { [userId] = UserInfoWithName(userId, string.Empty, string.Empty).WithEmail("human@example.org") }));
        var fail = true;
        _tokenProvider.Create(Arg.Any<Guid>()).Returns(_ => preparationFails && fail
            ? throw new System.Security.Cryptography.CryptographicException("key unavailable") : "token");
        _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                (await repo.GetInvitationsAsync(survey.Id)).Where(invitation => invitation.SentAt is not null)
                    .Select(invitation => invitation.UserId).Should().NotContain(userId,
                    "the invitation is unsent until the outbox accepts it");
                if (fail) throw new InvalidOperationException("outbox unavailable");
            });
        var invitations = CreateInvitations(repository: repo);

        var first = await invitations.SendInvitesAsync(survey.Id);
        first.Failed.Should().Be(1);
        var unsent = (await repo.GetInvitationsAsync(survey.Id)).Should().ContainSingle().Subject;
        unsent.SentAt.Should().BeNull();
        unsent.LatestEmailStatus.Should().Be(EmailOutboxStatus.Failed);
        if (existingParticipation) unsent.Id.Should().Be(participationId);

        fail = false;
        var retry = await invitations.SendInvitesAsync(survey.Id);
        retry.EmailsQueued.Should().Be(1);
        retry.Failed.Should().Be(0);
        var sent = (await repo.GetInvitationsAsync(survey.Id)).Should().ContainSingle().Subject;
        sent.Id.Should().Be(unsent.Id);
        sent.SentAt.Should().Be(_clock.GetCurrentInstant());
        sent.LatestEmailStatus.Should().Be(EmailOutboxStatus.Queued);
        (await invitations.SendInvitesAsync(survey.Id)).InvitationsProcessed.Should().Be(0);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendInvitesAsync_SendThrows_MarksFailed(bool preparationFails)
    {
        var teamId = Guid.NewGuid();
        Guid b = Guid.NewGuid(), c = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(TeamWith(teamId, b, c));

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [b] = UserInfoWithName(b, string.Empty, string.Empty).WithEmail("b@example.org"), [c] = UserInfoWithName(c, string.Empty, string.Empty).WithEmail("c@example.org") }));
        var calls = 0;
        if (preparationFails)
            _tokenProvider.Create(Arg.Any<Guid>()).Returns(_ => calls++ == 0
                ? throw new System.Security.Cryptography.CryptographicException("key unavailable") : "token");
        else
            _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
                .Returns(_ => calls++ == 0 ? throw new InvalidOperationException("boom") : Task.CompletedTask);

        var result = await CreateInvitations().SendInvitesAsync(survey.Id);

        result.InvitationsProcessed.Should().Be(2);
        result.EmailsQueued.Should().Be(1);
        result.Failed.Should().Be(1);
        await _repo.Received(1).UpdateInvitationStatusAsync(
            Arg.Any<Guid>(), EmailOutboxStatus.Failed, Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyInvitesSent, "Survey", survey.Id,
            "Processed 2 invitation(s); 1 email(s) queued, 1 failed.", Arg.Any<Guid>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendInvitesAsync_CancelledMidBatch_FinishesBatch(bool upgradePublicParticipation)
    {
        var teamId = Guid.NewGuid();
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(TeamWith(teamId, first, second));

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo> { [first] = UserInfoWithName(first, string.Empty, string.Empty).WithEmail("first@example.org"), [second] = UserInfoWithName(second, string.Empty, string.Empty).WithEmail("second@example.org") }));
        using var request = new CancellationTokenSource();
        _repo.AddInvitationAsync(Arg.Any<SurveyInvitation>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                await request.CancelAsync();
            });
        if (upgradePublicParticipation)
        {
            var participation = new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = survey.Id, UserId = first };
            _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>()).Returns([participation]);
            _repo.UpdateInvitationStatusAsync(participation.Id, EmailOutboxStatus.Queued, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
                .Returns(async call =>
                {
                    call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                    await request.CancelAsync();
                });
        }
        _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var result = await CreateInvitations().SendInvitesAsync(survey.Id, request.Token);

        result.InvitationsProcessed.Should().Be(2);
        result.EmailsQueued.Should().Be(2);
        result.Failed.Should().Be(0);
        await _emailService.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.RecipientEmail == "first@example.org"), CancellationToken.None);
        await _emailService.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.RecipientEmail == "second@example.org"), CancellationToken.None);
        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyInvitesSent, "Survey", survey.Id, Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task SendInvitesAsync_NotOpen_ReturnsRefusal()
    {
        var survey = SurveyWith(SurveyStatus.Draft, SurveyAudienceType.Team, Guid.NewGuid());
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateInvitations().SendInvitesAsync(survey.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("Invitations can only be sent for an Open survey.");
    }

    [HumansFact]
    public async Task SendInvitesAsync_NullAudience_ReturnsRefusal()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateInvitations().SendInvitesAsync(survey.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("Survey has no audience to invite.");
    }

    [HumansFact]
    public async Task SendInvitesAsync_TeamAudienceNoTeam_ReturnsRefusal()
    {
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateInvitations().SendInvitesAsync(
            survey.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("A team is required for the Team audience.");
        await _repo.DidNotReceive().AddInvitationAsync(
            Arg.Any<SurveyInvitation>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendDueRemindersAsync_OneDue_StampsReminder()
    {
        var now = _clock.GetCurrentInstant();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        var userId = Guid.NewGuid();
        var inv = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            SentAt = now - Duration.FromDays(8),
            LatestEmailStatus = EmailOutboxStatus.Sent,
        };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation> { inv });
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [userId] = UserInfoWithName(userId, "Sparkle").WithEmail("u@example.org") }));

        var count = await CreateReminderSender().SendDueRemindersAsync();

        count.Should().Be(1);
        await _emailService.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m =>
                m.TemplateName == "survey_reminder"
                && m.RecipientEmail == "u@example.org"
                && m.RecipientName == "Sparkle"),
            Arg.Any<CancellationToken>());
        await _repo.Received(1).SetReminderSentAsync(inv.Id, now, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyReminderSent, "Survey", Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData("es", "Spanish title")]
    [InlineData("it", "English title")]
    [InlineData("unsupported", "English title")]
    [InlineData(null, "English title")]
    public async Task SendDueRemindersAsync_ResolvesTitleForEachRecipient(
        string? preferredCulture, string expectedTitle)
    {
        var now = _clock.GetCurrentInstant();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        survey.Title = new LocalizedText(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = "English title",
            ["es"] = "Spanish title",
            ["de"] = "German title",
        });
        var firstUser = Guid.NewGuid();
        var secondUser = Guid.NewGuid();
        var invitations = new List<SurveyInvitation>
        {
            new() { Id = Guid.NewGuid(), SurveyId = survey.Id, UserId = firstUser,
                SentAt = now - Duration.FromDays(8), LatestEmailStatus = EmailOutboxStatus.Sent, },
            new() { Id = Guid.NewGuid(), SurveyId = survey.Id, UserId = secondUser,
                SentAt = now - Duration.FromDays(8), LatestEmailStatus = EmailOutboxStatus.Sent, },
        };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(invitations);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>
            {
                [firstUser] = (UserInfoWithName(firstUser, "First") with { PreferredLanguage = preferredCulture! }).WithEmail("first@example.org"),
                [secondUser] = (UserInfoWithName(secondUser, "Second") with { PreferredLanguage = "de" }).WithEmail("second@example.org"),
            }));

        (await CreateReminderSender().SendDueRemindersAsync()).Should().Be(2);

        var messages = _emailService.ReceivedCalls().Select(call => call.GetArguments()[0])
            .OfType<EmailMessage>().ToList();
        messages.Should().HaveCount(2);
        var first = messages.Single(m => string.Equals(m.RecipientEmail, "first@example.org", StringComparison.Ordinal));
        first.Subject.Should().Be("Reminder: " + expectedTitle);
        first.HtmlBody.Should().Contain(expectedTitle);
        var second = messages.Single(m => string.Equals(m.RecipientEmail, "second@example.org", StringComparison.Ordinal));
        second.Subject.Should().Be("Reminder: German title");
        second.HtmlBody.Should().Contain("German title");
        await _repo.Received(1).GetByIdAsync(survey.Id, Arg.Any<CancellationToken>());
        foreach (var invitation in invitations)
            await _repo.Received(1).SetReminderSentAsync(invitation.Id, now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendDueRemindersAsync_PastClosesAt_SkipsSurvey()
    {
        var now = _clock.GetCurrentInstant();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        survey.ClosesAt = now - Duration.FromDays(1);
        var userId = Guid.NewGuid();
        var inv = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            SentAt = now - Duration.FromDays(8),
            LatestEmailStatus = EmailOutboxStatus.Sent,
        };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation> { inv });
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [userId] = UserInfoWithName(userId, "Sparkle").WithEmail("u@example.org") }));

        var count = await CreateReminderSender().SendDueRemindersAsync();

        // The link would land on the Closed page, and the one-shot ReminderSentAt would be spent.
        count.Should().Be(0);
        await _emailService.DidNotReceive().SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().SetReminderSentAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendDueRemindersAsync_BeforeOpensAt_SkipsSurvey()
    {
        var now = _clock.GetCurrentInstant();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        survey.OpensAt = now + Duration.FromDays(1);
        var userId = Guid.NewGuid();
        var inv = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            SentAt = now - Duration.FromDays(8),
            LatestEmailStatus = EmailOutboxStatus.Sent,
        };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation> { inv });
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [userId] = UserInfoWithName(userId, "Sparkle").WithEmail("u@example.org") }));

        var count = await CreateReminderSender().SendDueRemindersAsync();

        count.Should().Be(0);
        await _repo.DidNotReceive().SetReminderSentAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SendDueRemindersAsync_NoneDue_ReturnsZero()
    {
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation>());

        var count = await CreateReminderSender().SendDueRemindersAsync();

        count.Should().Be(0);
        await _emailService.DidNotReceive().SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().SetReminderSentAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "")]
    [InlineData(true, " \t ")]
    public async Task SendDueRemindersAsync_NoEmail_SkipsInvitee(bool userExists, string? email)
    {
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        var userId = Guid.NewGuid();
        var inv = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            SentAt = _clock.GetCurrentInstant() - Duration.FromDays(9),
            LatestEmailStatus = EmailOutboxStatus.Sent,
        };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation> { inv });
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(userExists
                ? new Dictionary<Guid, UserInfo> { [userId] = UserInfoWithName(userId, "Tester").WithEmail(email) }
                : new Dictionary<Guid, UserInfo>()));

        var count = await CreateReminderSender().SendDueRemindersAsync();

        count.Should().Be(0);
        await _emailService.DidNotReceive().SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().SetReminderSentAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    public enum ReminderShutdownStage { Metadata, AfterMetadata, AfterEnqueue, EnqueueFailure, StampFailure, EarlierFailure }

    [HumansTheory]
    [InlineData(ReminderShutdownStage.Metadata)]
    [InlineData(ReminderShutdownStage.AfterMetadata)]
    [InlineData(ReminderShutdownStage.AfterEnqueue)]
    [InlineData(ReminderShutdownStage.EnqueueFailure)]
    [InlineData(ReminderShutdownStage.StampFailure)]
    [InlineData(ReminderShutdownStage.EarlierFailure)]
    public async Task SendDueRemindersAsync_Shutdown_FinishesStartedDelivery(ReminderShutdownStage stage)
    {
        using var shutdown = new CancellationTokenSource();
        var now = _clock.GetCurrentInstant();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        var first = new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = survey.Id, UserId = Guid.NewGuid() };
        var second = new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = survey.Id, UserId = Guid.NewGuid() };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), shutdown.Token).Returns([first, second]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), shutdown.Token)
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>
            {
                [first.UserId] = UserInfoWithName(first.UserId, "First").WithEmail("first@example.org"),
                [second.UserId] = UserInfoWithName(second.UserId, "Second").WithEmail("second@example.org"),
            }));
        var canceled = new OperationCanceledException("Dependency canceled");
        var failure = new InvalidOperationException("Earlier delivery failed");
        _repo.GetByIdAsync(survey.Id, shutdown.Token).Returns(async _ =>
        {
            if (stage is not (ReminderShutdownStage.Metadata or ReminderShutdownStage.AfterMetadata)) return (Survey?)survey;
            await shutdown.CancelAsync();
            if (stage == ReminderShutdownStage.Metadata) throw canceled;
            return (Survey?)survey;
        });
        _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            if (stage == ReminderShutdownStage.StampFailure) return;
            await shutdown.CancelAsync();
            if (stage == ReminderShutdownStage.EnqueueFailure) throw canceled;
            if (stage == ReminderShutdownStage.EarlierFailure) throw failure;
        });
        _repo.SetReminderSentAsync(first.Id, now, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            if (stage != ReminderShutdownStage.StampFailure) return;
            await shutdown.CancelAsync();
            throw canceled;
        });

        var action = () => CreateReminderSender().SendDueRemindersAsync(shutdown.Token);
        var failed = stage is ReminderShutdownStage.EnqueueFailure or ReminderShutdownStage.StampFailure or ReminderShutdownStage.EarlierFailure;
        if (failed)
        {
            var error = await action.Should().ThrowAsync<AggregateException>();
            var inner = error.Which.InnerExceptions.Should().ContainSingle().Subject;
            if (stage == ReminderShutdownStage.EarlierFailure) inner.Should().BeSameAs(failure);
            else inner.Should().BeOfType<InvalidOperationException>().Which.InnerException.Should().BeSameAs(canceled);
        }
        else
            await action.Should().ThrowAsync<OperationCanceledException>();

        await _emailService.DidNotReceive().SendAsync(
            Arg.Is<EmailMessage>(m => m.DeliveryId == second.Id), Arg.Any<CancellationToken>());
        if (stage is not (ReminderShutdownStage.Metadata or ReminderShutdownStage.AfterMetadata))
            await _emailService.Received(1).SendAsync(Arg.Any<EmailMessage>(), CancellationToken.None);
        if (stage == ReminderShutdownStage.AfterEnqueue)
            await _repo.Received(1).SetReminderSentAsync(first.Id, now, CancellationToken.None);
        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyReminderSent, "Survey", Guid.Empty,
            Arg.Is<string>(s => s.Contains(stage == ReminderShutdownStage.AfterEnqueue ? "Sent 1" : "Sent 0")
                && (!failed || s.Contains("1 failed"))), "SurveyService");
    }

    public enum ReminderFailureStage { Metadata, Preparation, Enqueue, Stamp }

    [HumansTheory]
    [InlineData(ReminderFailureStage.Metadata)]
    [InlineData(ReminderFailureStage.Preparation)]
    [InlineData(ReminderFailureStage.Enqueue)]
    [InlineData(ReminderFailureStage.Stamp)]
    public async Task SendDueRemindersAsync_Retry_ReusesDeliveryIds(ReminderFailureStage failureStage)
    {
        var now = _clock.GetCurrentInstant();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        Guid userA = Guid.NewGuid(), userB = Guid.NewGuid();
        var invA = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userA,
            SentAt = now - Duration.FromDays(8),
            LatestEmailStatus = EmailOutboxStatus.Sent,
        };
        var invB = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userB,
            SentAt = now - Duration.FromDays(8),
            LatestEmailStatus = EmailOutboxStatus.Sent,
        };
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation> { invA, invB });
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo> { [userA] = UserInfoWithName(userA, string.Empty, string.Empty).WithEmail("a@example.org"), [userB] = UserInfoWithName(userB, string.Empty, string.Empty).WithEmail("b@example.org") }));
        var failure = new InvalidOperationException("Reminder handoff failed");
        var recovered = false;
        if (failureStage == ReminderFailureStage.Metadata)
            _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException<Survey?>(failure), _ => Task.FromResult<Survey?>(survey));
        else if (failureStage == ReminderFailureStage.Preparation)
            _tokenProvider.Create(invA.Id).Returns(_ => recovered ? "recovered-token" : throw failure);
        else if (failureStage == ReminderFailureStage.Enqueue)
            _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException(failure), _ => Task.CompletedTask);
        else
            _repo.SetReminderSentAsync(invA.Id, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException(failure), _ => Task.CompletedTask);

        var action = () => CreateReminderSender().SendDueRemindersAsync();

        var error = await action.Should().ThrowAsync<AggregateException>();
        error.Which.InnerExceptions.Should().ContainSingle().Which.Should().BeSameAs(failure);
        await _emailService.Received(failureStage is ReminderFailureStage.Metadata or ReminderFailureStage.Preparation ? 1 : 2)
            .SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
        // A stays unstamped (retried next run); B is stamped.
        if (failureStage != ReminderFailureStage.Stamp)
            await _repo.DidNotReceive().SetReminderSentAsync(invA.Id, Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        await _repo.Received(1).SetReminderSentAsync(invB.Id, now, Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyReminderSent, "Survey", Guid.Empty,
            Arg.Is<string>(description => description.Contains("1 failed")), "SurveyService");

        recovered = true;
        _repo.GetInvitationsDueForReminderAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation> { invA });

        (await action()).Should().Be(1);
        await _emailService.Received(failureStage is ReminderFailureStage.Metadata or ReminderFailureStage.Preparation ? 1 : 2).SendAsync(
            Arg.Is<EmailMessage>(message => message.RecipientEmail == "a@example.org" && message.DeliveryId == invA.Id),
            Arg.Any<CancellationToken>());
        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(message => message.RecipientEmail == "b@example.org" && message.DeliveryId == invB.Id),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetInviteStatusesAsync_NoBurnerName_UsesUserId()
    {
        var surveyId = Guid.NewGuid();
        Guid known = Guid.NewGuid(), unknown = Guid.NewGuid();
        var knownInvite = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = known,
            SentAt = _clock.GetCurrentInstant(),
            LatestEmailStatus = EmailOutboxStatus.Sent,
            Started = true,
            Completed = true,
        };
        var unknownInvite = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = unknown,
            SentAt = _clock.GetCurrentInstant(),
            LatestEmailStatus = EmailOutboxStatus.Queued,
        };
        _repo.GetInvitationsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation> { knownInvite, unknownInvite });
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [known] = UserInfoWithName(known, "Sparkle") }));

        var rows = await CreateInvitations().GetInviteStatusesAsync(surveyId);

        rows.Should().HaveCount(2);
        var knownRow = rows.Single(r => r.UserId == known);
        knownRow.Name.Should().Be("Sparkle");
        knownRow.EmailStatus.Should().Be(EmailOutboxStatus.Sent);
        knownRow.Started.Should().BeTrue();
        knownRow.Completed.Should().BeTrue();
        rows.Single(r => r.UserId == unknown).Name.Should().Be(unknown.ToString());
    }

    [HumansFact]
    public async Task GetOfficialLinkAsync_UnspentInvitation_IsUsed()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.PublicSlug = "public-fallback";
        var userId = Guid.NewGuid();
        var invitation = InvitationFor(survey.Id, userId);
        invitation.SentAt = _clock.GetCurrentInstant();
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([invitation]);
        _tokenProvider.Create(invitation.Id).Returns("official-token");

        var link = await CreateService().GetOfficialLinkAsync(
            survey.Id, userId);

        link.Should().Be(new SurveyOfficialLink("official-token", null));
    }

    [HumansFact]
    public async Task GetOfficialLinkAsync_NoInvitation_UsesPublicSlug()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.PublicSlug = "public-survey";
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var link = await CreateService().GetOfficialLinkAsync(
            survey.Id, Guid.NewGuid());

        link.Should().Be(new SurveyOfficialLink(null, "public-survey"));
    }

    private (Survey Survey, SurveyInvitation Invitation, Guid UserId) UnansweredSetup(
        SurveyStatus status = SurveyStatus.Open, bool sent = true)
    {
        var survey = SurveyWith(status, null, null);
        var userId = Guid.NewGuid();
        var invitation = InvitationFor(survey.Id, userId);
        invitation.SentAt = sent ? _clock.GetCurrentInstant() : null;
        _repo.GetAllSummariesAsync(Arg.Any<CancellationToken>()).Returns([survey]);
        _repo.GetInvitationsForUserAsync(userId, Arg.Any<CancellationToken>()).Returns([invitation]);
        _tokenProvider.Create(invitation.Id).Returns("my-token");
        return (survey, invitation, userId);
    }

    private Task<IReadOnlyList<SurveyToAnswer>> UnansweredAsync(Guid userId) =>
        CreateService().GetUnansweredAsync(userId, "en");

    [HumansFact]
    public async Task GetUnansweredAsync_OpenInvitation_ListsTokenLink()
    {
        var (survey, _, userId) = UnansweredSetup();

        (await UnansweredAsync(userId)).Should().Equal(
            new SurveyToAnswer(survey.Id, "My Survey", new SurveyOfficialLink("my-token", null)));
    }

    [HumansFact]
    public async Task GetUnansweredAsync_Completed_Skipped()
    {
        var (_, invitation, userId) = UnansweredSetup();
        invitation.Completed = true;

        (await UnansweredAsync(userId)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetUnansweredAsync_ClosedSurvey_Skipped()
    {
        var (_, _, userId) = UnansweredSetup(SurveyStatus.Closed);

        (await UnansweredAsync(userId)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetUnansweredAsync_PastClosesAt_Skipped()
    {
        var (survey, _, userId) = UnansweredSetup();
        survey.ClosesAt = _clock.GetCurrentInstant() - Duration.FromHours(1);

        (await UnansweredAsync(userId)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetUnansweredAsync_UnsentParticipation_UsesPublicSlug()
    {
        var (survey, _, userId) = UnansweredSetup(sent: false);
        survey.PublicSlug = "public-survey";

        (await UnansweredAsync(userId)).Should().ContainSingle()
            .Which.Link.Should().Be(new SurveyOfficialLink(null, "public-survey"));
    }

    private static UserInfo UserInfoWithName(Guid id, string burnerName, string culture = "en") => new(
        id, burnerName, culture, Instant.MinValue, null, null, null, null,
        null, null, null, null, null,
        [], [], null);

    private static SurveyInvitation InvitationFor(Guid surveyId, Guid userId) => new()
    {
        Id = Guid.NewGuid(),
        SurveyId = surveyId,
        UserId = userId,
        CreatedAt = Instant.MinValue,
    };

    [HumansFact]
    public async Task ResolveAnswerContextAsync_TokenFails_ReturnsTokenFailure()
    {
        _tokenProvider.Resolve("bad").Returns((null, SurveyLinkFailure.Expired));

        var link = await CreateResponses().ResolveAnswerContextAsync("bad");

        link.Should().Be(SurveyAnswerLink.Failed(SurveyLinkFailure.Expired));
        await _repo.DidNotReceive().GetInvitationByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(true, false, ResponseAnonymity.CompletionTracked)]
    [InlineData(false, true, null)]
    [InlineData(false, false, ResponseAnonymity.Identified)]
    public async Task ResolveAnswerContextAsync_Representation_UsesSurveyRules(
        bool vote, bool allowAnonymous, ResponseAnonymity? expected)
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.IsAsociadoVote = vote;
        survey.AllowAnonymous = allowAnonymous;
        var invitation = InvitationFor(survey.Id, Guid.NewGuid());
        _tokenProvider.Resolve("good").Returns((invitation.Id, null));
        _repo.GetInvitationByIdAsync(invitation.Id, Arg.Any<CancellationToken>()).Returns(invitation);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var context = (await CreateResponses().ResolveAnswerContextAsync("good")).Context!;

        context.FixedAnonymity.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task ResolveAnswerContextAsync_ClosingWindow_ReportsAvailability(int closesInMinutes, bool expected)
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.ClosesAt = _clock.GetCurrentInstant() + Duration.FromMinutes(closesInMinutes);
        var invitation = InvitationFor(survey.Id, Guid.NewGuid());
        _tokenProvider.Resolve("good").Returns((invitation.Id, null));
        _repo.GetInvitationByIdAsync(invitation.Id, Arg.Any<CancellationToken>()).Returns(invitation);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetIdByPublicSlugAsync("feedback", Arg.Any<CancellationToken>()).Returns(survey.Id);
        var service = CreateResponses();

        var invited = (await service.ResolveAnswerContextAsync("good")).Context!;
        var publicContext = await service.ResolvePublicContextAsync("feedback", null);

        invited.IsAnswerable.Should().Be(expected);
        publicContext!.IsAnswerable.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData(0, 1)]
    [InlineData(2, 3)]
    public async Task GetWizardContextAsync_Page_ResolvesVisibleGraph(int page, int expectedPage)
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var trigger = Guid.NewGuid();
        var visible = Guid.NewGuid();
        survey.Questions =
        [
            new SurveyQuestion { Id = trigger, PageNumber = 1, Type = SurveyQuestionType.SingleChoice },
            new SurveyQuestion
            {
                Id = Guid.NewGuid(), PageNumber = 2, Type = SurveyQuestionType.ShortText,
                ShowIf = new BranchCondition
                {
                    Combine = BranchCombine.All,
                    Clauses = [new BranchClause { QuestionId = trigger, Operator = BranchOperator.Is, OptionValues = ["yes"] }],
                },
            },
            new SurveyQuestion { Id = visible, PageNumber = 3, Type = SurveyQuestionType.ShortText },
        ];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var state = new SurveyWizardState
        {
            SurveyId = survey.Id,
            CurrentPage = page,
            Answers = new Dictionary<string, SurveyWizardAnswer>(StringComparer.Ordinal)
            {
                [trigger.ToString()] = new() { SelectedOptionValues = ["no"] },
            },
        };

        var context = await CreateResponses().GetWizardContextAsync(state);

        context.ClosedReason.Should().BeNull();
        context.Page.Should().Be(expectedPage);
        context.Questions.Select(question => question.Id).Should().Equal(expectedPage == 1 ? trigger : visible);
        context.Pages.Should().Equal(1, 3);
        state.CurrentPage.Should().Be(page, "rendering persists the service's navigation result");
    }

    [HumansFact]
    public async Task GetWizardContextAsync_EmptySurvey_ReportsEmpty()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var context = await CreateResponses().GetWizardContextAsync(
            new SurveyWizardState { SurveyId = survey.Id });

        context.ClosedReason.Should().Be("empty");
    }

    [HumansFact]
    public async Task GetWizardContextAsync_IneligibleAsociado_ClosesVote()
    {
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Asociados, null);
        survey.IsAsociadoVote = true;
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var context = await CreateResponses().GetWizardContextAsync(
            new SurveyWizardState { SurveyId = survey.Id, UserId = Guid.NewGuid() });

        context.Refusal.Should().Be(SurveyWizardOutcome.Ineligible);
        context.ClosedReason.Should().Be("ineligible-asociado");
        context.Questions.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ResolveAnswerContextAsync_ExistingDraft_FlagsResumable()
    {
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        var userId = Guid.NewGuid();
        var invitation = InvitationFor(survey.Id, userId);
        var questionId = Guid.NewGuid();
        var ranked = new RankedAnswer([["a"], ["b"]], ["c"]);
        var draft = new SurveyResponse
        {
            Id = Guid.NewGuid(),
            SurveyId = survey.Id,
            UserId = userId,
            InvitationId = invitation.Id,
            Anonymity = ResponseAnonymity.Identified,
            Answers = new List<SurveyAnswer>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    QuestionId = questionId,
                    SelectedOptionValues = ["yes"],
                    TextValue = "note",
                    RatingValue = 4,
                    RankedValue = ranked,
                },
            },
        };

        _tokenProvider.Resolve("good").Returns((invitation.Id, null));
        _repo.GetInvitationByIdAsync(invitation.Id, Arg.Any<CancellationToken>()).Returns(invitation);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetDraftResponseAsync(survey.Id, userId, Arg.Any<CancellationToken>()).Returns(draft);

        var ctx = (await CreateResponses().ResolveAnswerContextAsync("good")).Context;

        ctx.Should().NotBeNull();
        ctx.SurveyId.Should().Be(survey.Id);
        ctx.InvitationId.Should().Be(invitation.Id);
        ctx.UserId.Should().Be(userId);
        ctx.HasResumableDraft.Should().BeTrue();
        ctx.DraftResponseId.Should().Be(draft.Id);
        ctx.Definition.Status.Should().Be(SurveyStatus.Open);
        ctx.DraftAnswers.Should().ContainSingle();
        var answer = ctx.DraftAnswers[0];
        answer.QuestionId.Should().Be(questionId);
        answer.SelectedOptionValues.Should().ContainInOrder("yes");
        answer.TextValue.Should().Be("note");
        answer.RatingValue.Should().Be(4);
        answer.RankedValue.Should().Be(ranked);
    }

    [HumansFact]
    public async Task ResolveAnswerContextAsync_NoInvitation_ReturnsInvitationNotFound()
    {
        var invitationId = Guid.NewGuid();
        _tokenProvider.Resolve("orphan").Returns((invitationId, null));
        _repo.GetInvitationByIdAsync(invitationId, Arg.Any<CancellationToken>()).Returns((SurveyInvitation?)null);

        var link = await CreateResponses().ResolveAnswerContextAsync("orphan");

        link.Should().Be(SurveyAnswerLink.Failed(SurveyLinkFailure.InvitationNotFound));
    }

    [HumansFact]
    public async Task ResolveAnswerContextAsync_InvitationCompleted_ReturnsAlreadyAnswered()
    {
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        var invitation = InvitationFor(survey.Id, Guid.NewGuid());
        invitation.Completed = true;
        _tokenProvider.Resolve("spent").Returns((invitation.Id, null));
        _repo.GetInvitationByIdAsync(invitation.Id, Arg.Any<CancellationToken>()).Returns(invitation);

        var link = await CreateResponses().ResolveAnswerContextAsync("spent");

        link.Should().Be(SurveyAnswerLink.Failed(SurveyLinkFailure.AlreadyAnswered));
        await _repo.DidNotReceive().GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ResolveAnswerContextAsync_NonAsociadoOnVote_IsRejected()
    {
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Asociados, null);
        survey.IsAsociadoVote = true;
        var userId = Guid.NewGuid();
        var invitation = InvitationFor(survey.Id, userId);
        _tokenProvider.Resolve("vote").Returns((invitation.Id, null));
        _repo.GetInvitationByIdAsync(invitation.Id, Arg.Any<CancellationToken>()).Returns(invitation);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Asociado(userId, MembershipTier.Colaborador));

        var ctx = (await CreateResponses().ResolveAnswerContextAsync(
            "vote")).Context;

        ctx.Should().NotBeNull();
        ctx.IsEligible.Should().BeFalse();
        ctx.HasResumableDraft.Should().BeFalse();
        await _repo.DidNotReceive().GetDraftResponseAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("MISSING", 0)]
    [InlineData("a", 80)]
    [InlineData("😀", 80)]
    public async Task ResolvePublicContextAsync_UnknownSlug_ReturnsNull(string text, int repeat)
    {
        var slug = repeat == 0 ? text : string.Concat(Enumerable.Repeat(text, repeat));
        var normalized = slug.ToLowerInvariant();
        _repo.GetIdByPublicSlugAsync(normalized, Arg.Any<CancellationToken>()).Returns((Guid?)null);

        var ctx = await CreateResponses().ResolvePublicContextAsync(
            slug, null);

        ctx.Should().BeNull();
        // Lookup uses the normalised (lower-cased/trimmed) slug.
        await _repo.Received(1).GetIdByPublicSlugAsync(normalized, Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("   ", 0)]
    [InlineData(" Admin ", 0)]
    [InlineData(" ANSWER ", 0)]
    [InlineData("a", 81)]
    [InlineData("😀", 81)]
    public async Task ResolvePublicContextAsync_InvalidSlug_ReturnsNull(string text, int repeat)
    {
        var slug = repeat == 0 ? text : string.Concat(Enumerable.Repeat(text, repeat));
        var ctx = await CreateResponses().ResolvePublicContextAsync(
            slug, null);

        ctx.Should().BeNull();
        await _repo.DidNotReceive().GetIdByPublicSlugAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ResolvePublicContextAsync_KnownSlug_ReturnsContext()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.PublicSlug = "feedback";
        survey.AllowAnonymous = true;
        _repo.GetIdByPublicSlugAsync("feedback", Arg.Any<CancellationToken>()).Returns(survey.Id);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var ctx = await CreateResponses().ResolvePublicContextAsync(
            " Feedback ", null);

        ctx.Should().NotBeNull();
        ctx.SurveyId.Should().Be(survey.Id);
        ctx.Definition.Id.Should().Be(survey.Id);
        ctx.Definition.Status.Should().Be(SurveyStatus.Open);
        ctx.Access.Should().Be(SurveyPublicAccess.Allowed);
        ctx.FixedAnonymity.Should().Be(ResponseAnonymity.Anonymous);
    }

    [HumansFact]
    public async Task ResolvePublicContextAsync_AnonymousDisallowed_RequiresSignIn()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.PublicSlug = "feedback";
        survey.AllowAnonymous = false;
        _repo.GetIdByPublicSlugAsync("feedback", Arg.Any<CancellationToken>()).Returns(survey.Id);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var ctx = await CreateResponses().ResolvePublicContextAsync(
            "feedback", null);

        ctx.Should().NotBeNull();
        ctx.Access.Should().Be(SurveyPublicAccess.AuthenticationRequired);
    }

    [HumansFact]
    public async Task ResolvePublicContextAsync_NoAudience_AllowsAnyHuman()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.PublicSlug = "feedback";
        survey.AllowAnonymous = false;
        var userId = Guid.NewGuid();
        _repo.GetIdByPublicSlugAsync("feedback", Arg.Any<CancellationToken>()).Returns(survey.Id);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var ctx = await CreateResponses().ResolvePublicContextAsync(
            "feedback", userId);

        ctx.Should().NotBeNull();
        ctx.Access.Should().Be(SurveyPublicAccess.Allowed);
        ctx.FixedAnonymity.Should().Be(ResponseAnonymity.Identified);
        await _teamService.DidNotReceive()
            .GetTeamAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ResolvePublicContextAsync_TeamAudience_ChecksCurrentTeam()
    {
        var teamId = Guid.NewGuid();
        var eligibleUserId = Guid.NewGuid();
        var ineligibleUserId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, teamId);
        survey.PublicSlug = "board-vote";
        survey.AllowAnonymous = false;
        _repo.GetIdByPublicSlugAsync("board-vote", Arg.Any<CancellationToken>()).Returns(survey.Id);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>())
            .Returns(TeamWith(teamId, eligibleUserId));

        var eligible = await CreateResponses().ResolvePublicContextAsync(
            "board-vote", eligibleUserId);
        var ineligible = await CreateResponses().ResolvePublicContextAsync(
            "board-vote", ineligibleUserId);

        eligible.Should().NotBeNull();
        eligible.Access.Should().Be(SurveyPublicAccess.Allowed);
        ineligible.Should().NotBeNull();
        ineligible.Access.Should().Be(SurveyPublicAccess.Ineligible);
    }

    [HumansFact]
    public async Task ResolvePublicContextAsync_IneligibleAsociado_ReportsVoteRefusal()
    {
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Asociados, null);
        survey.IsAsociadoVote = true;
        survey.AllowAnonymous = false;
        _repo.GetIdByPublicSlugAsync("vote", Arg.Any<CancellationToken>()).Returns(survey.Id);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var context = await CreateResponses().ResolvePublicContextAsync(
            "vote", Guid.NewGuid());

        context!.Access.Should().Be(SurveyPublicAccess.Ineligible);
        context.IneligibleReason.Should().Be("ineligible-asociado");
        context.FixedAnonymity.Should().Be(ResponseAnonymity.CompletionTracked);
    }

    [HumansFact]
    public async Task StartInvitedAsync_DraftExists_ReturnsIt()
    {
        var surveyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var existing = new SurveyResponse
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = userId,
            Anonymity = ResponseAnonymity.Identified,
        };
        _repo.GetDraftResponseAsync(surveyId, userId, Arg.Any<CancellationToken>()).Returns(existing);

        var id = await CreateResponses().StartInvitedAsync(
            surveyId, Guid.NewGuid(), userId, ResponseAnonymity.Identified,
            "en");

        id.Should().Be(existing.Id);
        await _repo.DidNotReceive().AddResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StartInvitedAsync_OverlappingStarts_ShareOneDraft(
        bool firstPublic, bool secondPublic)
    {
        var surveyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var participation = InvitationFor(surveyId, userId);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SurveyResponse? stored = null;
        var lookups = 0;
        _repo.GetOrCreateParticipationAsync(surveyId, userId, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(participation);
        _repo.GetDraftResponseAsync(surveyId, userId, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            var found = stored;
            if (Interlocked.Increment(ref lookups) == 1)
            {
                entered.TrySetResult();
                await resume.Task.WaitAsync(TestContext.Current.CancellationToken);
            }
            return found;
        });
        _repo.When(r => r.AddResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
            .Do(call => stored = call.Arg<SurveyResponse>());

        async Task<Guid?> StartAsync(bool publicStart)
        {
            var service = CreateResponses();
            return publicStart
                ? (await service.StartPublicAsync(
                    surveyId, userId, ResponseAnonymity.Identified, "en"))?.DraftResponseId
                : await service.StartInvitedAsync(
                    surveyId, participation.Id, userId, ResponseAnonymity.Identified, "en");
        }

        var first = StartAsync(firstPublic);
        Task<Guid?> second;
        try
        {
            await Task.WhenAny(first, entered.Task).WaitAsync(TimeSpan.FromSeconds(10));
            if (first.IsCompleted) await first;
            entered.Task.IsCompleted.Should().BeTrue();
            second = StartAsync(secondPublic);
        }
        finally
        {
            resume.TrySetResult();
        }
        var ids = await Task.WhenAll(first, second);

        ids.Should().OnlyContain(id => id == stored!.Id);
        await _repo.Received(1).AddResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task StartInvitedAsync_NoDraft_CreatesOne()
    {
        var surveyId = Guid.NewGuid();
        var invitationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        SurveyResponse? captured = null;
        _repo.GetDraftResponseAsync(surveyId, userId, Arg.Any<CancellationToken>()).Returns((SurveyResponse?)null);
        _repo.When(r => r.AddResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<SurveyResponse>());

        var id = await CreateResponses().StartInvitedAsync(
            surveyId, invitationId, userId, ResponseAnonymity.Identified,
            "es");

        captured.Should().NotBeNull();
        id.Should().Be(captured!.Id);
        captured.SurveyId.Should().Be(surveyId);
        captured.InvitationId.Should().Be(invitationId);
        captured.UserId.Should().Be(userId);
        captured.Anonymity.Should().Be(ResponseAnonymity.Identified);
        captured.InputMethod.Should().Be(SurveyInputMethod.UserSpecificLink);
        captured.Culture.Should().Be("es");
        captured.SubmittedAt.Should().BeNull();
        await _repo.Received(1).AddResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task StartInvitedAsync_Anonymous_MarksStartedWithoutDraft()
    {
        var invitationId = Guid.NewGuid();

        var id = await CreateResponses().StartInvitedAsync(
            Guid.NewGuid(), invitationId, Guid.NewGuid(), ResponseAnonymity.Anonymous,
            "en");

        id.Should().BeNull();
        await _repo.Received(1).MarkInvitationStartedAsync(invitationId);
        await _repo.DidNotReceive().AddResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task StartPublicAsync_Anonymous_CountsStart()
    {
        var surveyId = Guid.NewGuid();

        var start = await CreateResponses().StartPublicAsync(
            surveyId, null, ResponseAnonymity.Anonymous, "en");

        start.Should().NotBeNull();
        start.ParticipationId.Should().BeNull();
        await _repo.Received(1).IncrementPublicStartedAsync(surveyId);
        await _repo.DidNotReceiveWithAnyArgs().GetOrCreateParticipationAsync(default, default, default);
    }

    [HumansFact]
    public async Task StartPublicAsync_Identified_CreatesSlugDraft()
    {
        var surveyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var participation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = userId,
        };
        SurveyResponse? capturedDraft = null;
        _repo.GetOrCreateParticipationAsync(
                surveyId, userId, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>())
            .Returns(participation);
        _repo.GetDraftResponseAsync(surveyId, userId, Arg.Any<CancellationToken>())
            .Returns((SurveyResponse?)null);
        _repo.When(r => r.AddResponseAsync(
                Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
            .Do(call => capturedDraft = call.Arg<SurveyResponse>());

        var result = await CreateResponses().StartPublicAsync(
            surveyId, userId, ResponseAnonymity.Identified, "en");

        await _repo.Received(1).GetDraftResponseAsync(
            surveyId, userId);
        result.Should().NotBeNull();
        result.ParticipationId.Should().Be(participation.Id);
        result.DraftResponseId.Should().Be(capturedDraft!.Id);
        result.DraftAnswers.Should().BeEmpty();
        capturedDraft.InvitationId.Should().Be(participation.Id);
        capturedDraft.UserId.Should().Be(userId);
        capturedDraft.Anonymity.Should().Be(ResponseAnonymity.Identified);
        capturedDraft.InputMethod.Should().Be(SurveyInputMethod.Slug);
    }

    [HumansFact]
    public async Task StartPublicAsync_Tracked_KeepsDraftAnswers()
    {
        var surveyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var participation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = userId,
        };
        _repo.GetOrCreateParticipationAsync(
                surveyId,
                userId,
                Instant.FromUtc(1970, 1, 1, 0, 0),
                Arg.Any<CancellationToken>())
            .Returns(participation);
        var questionId = Guid.NewGuid();
        _repo.GetDraftResponseAsync(surveyId, userId, Arg.Any<CancellationToken>())
            .Returns(new SurveyResponse
            {
                Id = Guid.NewGuid(),
                SurveyId = surveyId,
                UserId = userId,
                Anonymity = ResponseAnonymity.Identified,
                Answers = [ChoiceAnswer(questionId, "yes")],
            });

        var result = await CreateResponses().StartPublicAsync(
            surveyId, userId, ResponseAnonymity.CompletionTracked, "en");

        result.Should().NotBeNull();
        result.ParticipationId.Should().Be(participation.Id);
        result.DraftResponseId.Should().BeNull();
        result.DraftAnswers.Should().ContainSingle()
            .Which.SelectedOptionValues.Should().ContainSingle("yes");
        await _repo.DidNotReceive().AddResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task StartPublicAsync_AlreadyCompleted_ReturnsRefusal()
    {
        var surveyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var participation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = userId,
            Completed = true,
        };
        _repo.GetOrCreateParticipationAsync(
                surveyId, userId, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>())
            .Returns(participation);

        var result = await CreateResponses().StartPublicAsync(
            surveyId, userId, ResponseAnonymity.Identified, "en");

        result.Should().BeNull();
        await _repo.DidNotReceive().AddResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceiveWithAnyArgs().IncrementPublicStartedAsync(default);
    }

    [HumansTheory]
    [InlineData(ResponseAnonymity.Identified, false)]
    [InlineData(ResponseAnonymity.Identified, true)]
    [InlineData(ResponseAnonymity.CompletionTracked, false)]
    [InlineData(ResponseAnonymity.CompletionTracked, true)]
    public async Task StartPublicAsync_MergedAccountCompleted_ReturnsRefusal(ResponseAnonymity anonymity, bool completed)
    {
        var surveyId = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var archived = Guid.NewGuid();
        _userService.GetUserInfoAsync(survivor, Arg.Any<CancellationToken>())
            .Returns(Asociado(survivor) with { MergedUserIds = [archived] });
        _repo.GetInvitationsAsync(surveyId, Arg.Any<CancellationToken>()).Returns([
            new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = surveyId, UserId = archived, Completed = completed },
        ]);
        _repo.GetOrCreateParticipationAsync(surveyId, survivor, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(new SurveyInvitation { Id = Guid.NewGuid(), SurveyId = surveyId, UserId = survivor });

        var started = await CreateResponses().StartPublicAsync(
            surveyId, survivor, anonymity, "en");

        if (completed)
        {
            started.Should().BeNull();
            await _repo.DidNotReceive().GetOrCreateParticipationAsync(
                Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
            await _repo.DidNotReceive().AddResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
        }
        else
        {
            started.Should().NotBeNull();
            await _repo.Received(1).GetOrCreateParticipationAsync(
                surveyId, survivor, Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(ResponseAnonymity.Identified, false)]
    [InlineData(ResponseAnonymity.Identified, true)]
    [InlineData(ResponseAnonymity.CompletionTracked, false)]
    [InlineData(ResponseAnonymity.CompletionTracked, true)]
    [InlineData(ResponseAnonymity.Anonymous, false)]
    public async Task AdvanceWizardAsync_MergedAccount_CompletesSurvivorsInvitation(
        ResponseAnonymity anonymity, bool completedAfterPreparation)
    {
        var survey = SurveyForSubmit(out var questionId, out _);
        survey.IsAsociadoVote = anonymity == ResponseAnonymity.CompletionTracked;
        var survivor = Guid.NewGuid();
        var archived = Guid.NewGuid();
        _userService.GetUserInfoAsync(survivor, Arg.Any<CancellationToken>())
            .Returns(Asociado(survivor) with { MergedUserIds = [archived] });
        var reads = 0;
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(_ =>
            [new SurveyInvitation
            {
                Id = Guid.NewGuid(), SurveyId = survey.Id, UserId = archived,
                Completed = !completedAfterPreparation || ++reads > 1,
            }]);
        var submission = new SurveySubmission(survey.Id, Guid.NewGuid(), survivor,
            anonymity == ResponseAnonymity.Identified ? Guid.NewGuid() : null,
            anonymity, SurveyInputMethod.UserSpecificLink, "en", [Ans(questionId, "yes")]);

        var outcome = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        outcome.Outcome.Should().Be(SurveyWizardOutcome.Submitted);
        await _repo.DidNotReceive().FinalizeIdentifiedResponseAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<IReadOnlyList<SurveyAnswer>>(), Arg.Any<Instant>(),
            Arg.Any<SurveyInputMethod>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().FinalizeCompletionTrackedResponseAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
        if (anonymity == ResponseAnonymity.Anonymous)
            await _repo.Received(1).AddFinalResponseAsync(Arg.Any<SurveyResponse>());
        else
            await _repo.DidNotReceive().AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task StartPublicAsync_Identified_RestoresDraftAnswers()
    {
        var surveyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var questionId = Guid.NewGuid();
        var participation = new SurveyInvitation
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = userId,
        };
        var draft = new SurveyResponse
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            InvitationId = participation.Id,
            UserId = userId,
            Anonymity = ResponseAnonymity.Identified,
            InputMethod = SurveyInputMethod.UserSpecificLink,
            Answers =
            [
                new SurveyAnswer
                {
                    Id = Guid.NewGuid(),
                    QuestionId = questionId,
                    SelectedOptionValues = ["yes"],
                    TextValue = "saved",
                },
            ],
        };
        _repo.GetOrCreateParticipationAsync(
                surveyId, userId, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>())
            .Returns(participation);
        _repo.GetDraftResponseAsync(surveyId, userId, Arg.Any<CancellationToken>())
            .Returns(draft);

        var result = await CreateResponses().StartPublicAsync(
            surveyId, userId, ResponseAnonymity.Identified, "en");

        await _repo.Received(1).GetDraftResponseAsync(
            surveyId, userId);
        result.Should().NotBeNull();
        result.DraftResponseId.Should().Be(draft.Id);
        result.DraftAnswers.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new SurveyAnswerInput(
                questionId, ["yes"], "saved", null));
        await _repo.DidNotReceive().AddResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    private Survey SurveyForSubmit(out Guid q1Id, out Guid q2Id)
    {
        q1Id = Guid.NewGuid();
        q2Id = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        survey.Questions = new List<SurveyQuestion>
        {
            new() { Id = q1Id, SurveyId = survey.Id, PageNumber = 1, Order = 1, Type = SurveyQuestionType.SingleChoice },
            new() { Id = q2Id, SurveyId = survey.Id, PageNumber = 1, Order = 2, Type = SurveyQuestionType.ShortText },
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        return survey;
    }

    private static SurveyAnswerInput Ans(Guid q, params string[] options) => new(q, [.. options], null, null);
    private static SurveyAnswerInput TextAns(Guid q, string text) => new(q, [], text, null);

    [HumansTheory]
    [InlineData("duplicate")]
    [InlineData("equal-ranks")]
    [InlineData("rejection")]
    public async Task AdvanceWizardAsync_InvalidRankedBallot_IsRejected(string violation)
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var questionId = Guid.NewGuid();
        var question = RankedQuestion(questionId, survey.Id);
        question.RankedSettings = RankedQuestionSettings.Default with
        {
            AllowEqualRanks = false,
            AllowReject = false,
        };
        survey.Questions = [question];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var ranked = violation switch
        {
            "duplicate" => new RankedAnswer([["a"], ["a"]], []),
            "equal-ranks" => new RankedAnswer([["a", "b"]], []),
            _ => new RankedAnswer([["a"]], ["b"]),
        };
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            [new SurveyAnswerInput(questionId, [], null, null, null, ranked)]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.InvalidAnswers.Should().BeEquivalentTo([questionId]);
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_ValidRankedBallot_IsNormalized()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var questionId = Guid.NewGuid();
        survey.Questions = [RankedQuestion(questionId, survey.Id)];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        SurveyResponse? saved = null;
        _repo.When(repo => repo.AddFinalResponseAsync(
                Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
            .Do(call => saved = call.Arg<SurveyResponse>());
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            [new SurveyAnswerInput(questionId, [], null, null, null,
                new RankedAnswer([["b", "unknown", "a"]], ["c"]))]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        saved.Should().NotBeNull();
        saved!.Answers.Should().ContainSingle().Which.RankedValue
            .Should().BeEquivalentTo(new RankedAnswer([["a", "b"]], ["c"]));
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_IdentifiedSubmit_FinalisesDraft()
    {
        var survey = SurveyForSubmit(out var q1Id, out var q2Id);
        var draftId = Guid.NewGuid();
        var invitationId = Guid.NewGuid();
        var submission = new SurveySubmission(
            survey.Id, invitationId, Guid.NewGuid(), draftId,
            ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink, "en",
            new List<SurveyAnswerInput> { Ans(q1Id, "yes"), TextAns(q2Id, "note") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        await _repo.Received(1).FinalizeIdentifiedResponseAsync(
            invitationId,
            draftId,
            Arg.Is<IReadOnlyList<SurveyAnswer>>(a => a.Count == 2),
            _clock.GetCurrentInstant(),
            SurveyInputMethod.UserSpecificLink,
            "en",
            Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_AsociadoSubmit_RechecksEligibility()
    {
        var survey = SurveyForSubmit(out var questionId, out _);
        survey.IsAsociadoVote = true;
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Asociado(userId, MembershipTier.Colaborador));
        var submission = new SurveySubmission(
            survey.Id, Guid.NewGuid(), userId, null,
            ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, "en",
            [Ans(questionId, "yes")]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Ineligible);
        await _repo.DidNotReceive().FinalizeCompletionTrackedResponseAsync(
            Arg.Any<Guid>(),
            Arg.Any<Guid>(),
            Arg.Any<SurveyResponse>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_IdentifiedAsociadoBallot_IsRejected()
    {
        var survey = SurveyForSubmit(out var questionId, out _);
        survey.IsAsociadoVote = true;
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Asociado(userId));
        var submission = new SurveySubmission(
            survey.Id, Guid.NewGuid(), userId, Guid.NewGuid(),
            ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink, "en",
            [Ans(questionId, "yes")]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Ineligible);
        await _repo.DidNotReceive().FinalizeIdentifiedResponseAsync(
            Arg.Any<Guid>(),
            Arg.Any<Guid>(),
            Arg.Any<IReadOnlyList<SurveyAnswer>>(),
            Arg.Any<Instant>(),
            Arg.Any<SurveyInputMethod>(),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_TrackedSubmit_StoresUnlinkedResponse()
    {
        var survey = SurveyForSubmit(out var q1Id, out _);
        var invitationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        SurveyResponse? captured = null;
        _repo.When(r => r.FinalizeCompletionTrackedResponseAsync(
                invitationId, userId, Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
            .Do(ci => captured = ci.Arg<SurveyResponse>());
        var submission = new SurveySubmission(
            survey.Id, invitationId, userId, null,
            ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, "en",
            new List<SurveyAnswerInput> { Ans(q1Id, "yes") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        captured.Should().NotBeNull();
        captured!.UserId.Should().BeNull();
        captured.InvitationId.Should().BeNull();
        captured.Anonymity.Should().Be(ResponseAnonymity.CompletionTracked);
        captured.SubmittedAt.Should().Be(_clock.GetCurrentInstant());
        await _repo.Received(1).FinalizeCompletionTrackedResponseAsync(
            invitationId, userId, captured, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdvanceWizardAsync_ConcurrentSubmits_KeepOneResponse(bool identified)
    {
        var pause = new PauseFirstResponseSave();
        var options = new DbContextOptionsBuilder<SurveysDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(pause).Options;
        await using var db = new SurveysDbContext(options);
        var repository = new SurveyRepository(new TestDbContextFactory<SurveysDbContext>(options));
        var survey = SurveyForSubmit(out _, out var questionId);
        var invitation = InvitationFor(survey.Id, Guid.NewGuid());
        db.Surveys.Add(survey);
        db.SurveyInvitations.Add(invitation);
        var anonymity = identified ? ResponseAnonymity.Identified : ResponseAnonymity.CompletionTracked;
        Guid? draftId = identified ? Guid.NewGuid() : null;
        if (draftId is { } id)
            db.SurveyResponses.Add(new SurveyResponse
            {
                Id = id,
                SurveyId = survey.Id,
                UserId = invitation.UserId,
                InvitationId = invitation.Id,
                Anonymity = anonymity,
                InputMethod = SurveyInputMethod.UserSpecificLink,
                Culture = "en",
            });
        await db.SaveChangesAsync();
        var submission = new SurveySubmission(
            survey.Id, invitation.Id, invitation.UserId, draftId,
            anonymity, SurveyInputMethod.UserSpecificLink, "en",
            [TextAns(questionId, "My answer")]);

        var first = CreateResponses(repository: repository).AdvanceWizardAsync(WizardState(survey, submission), 1, back: false, submission.Answers);
        Task second;
        try
        {
            await Task.WhenAny(first, pause.Entered.Task).WaitAsync(TimeSpan.FromSeconds(10));
            if (first.IsCompleted) await first;
            pause.Entered.Task.IsCompleted.Should().BeTrue("the first ballot save must be paused");
            var otherService = CreateResponses(repository: repository);
            second = identified
                ? otherService.SaveDraftAnswersAsync(draftId!.Value,
                    [TextAns(questionId, "Later draft")], SurveyInputMethod.Slug, "es")
                : otherService.AdvanceWizardAsync(WizardState(survey, submission), 1, back: false, submission.Answers);
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        await Task.WhenAll(first, second);

        db.ChangeTracker.Clear();
        var response = (await db.SurveyResponses.Include(item => item.Answers).ToListAsync())
            .Should().ContainSingle().Subject;
        response.UserId.Should().Be(identified ? invitation.UserId : null);
        response.InvitationId.Should().Be(identified ? invitation.Id : null);
        response.Anonymity.Should().Be(anonymity);
        response.Culture.Should().Be("en");
        response.InputMethod.Should().Be(SurveyInputMethod.UserSpecificLink);
        response.Answers.Should().ContainSingle().Which.TextValue.Should().Be("My answer");
        (await db.SurveyInvitations.SingleAsync()).Completed.Should().BeTrue();
    }

    private sealed class PauseFirstResponseSave : SaveChangesInterceptor
    {
        private int _paused;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<SurveyResponse>().Any(entry =>
                    entry.Entity.SubmittedAt is not null && entry.State is EntityState.Added or EntityState.Modified)
                && Interlocked.CompareExchange(ref _paused, 1, 0) == 0)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_AnonymousSubmit_LeavesInvitationUntouched()
    {
        var survey = SurveyForSubmit(out var q1Id, out _);
        SurveyResponse? captured = null;
        _repo.When(r => r.AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<SurveyResponse>());
        var submission = new SurveySubmission(
            survey.Id, Guid.NewGuid(), null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            new List<SurveyAnswerInput> { Ans(q1Id, "yes") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        captured.Should().NotBeNull();
        captured!.UserId.Should().BeNull();
        captured.InvitationId.Should().BeNull();
        captured.Anonymity.Should().Be(ResponseAnonymity.Anonymous);
        await _repo.DidNotReceive().FinalizeIdentifiedResponseAsync(
            Arg.Any<Guid>(),
            Arg.Any<Guid>(),
            Arg.Any<IReadOnlyList<SurveyAnswer>>(),
            Arg.Any<Instant>(),
            Arg.Any<SurveyInputMethod>(),
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().FinalizeCompletionTrackedResponseAsync(
            Arg.Any<Guid>(),
            Arg.Any<Guid>(),
            Arg.Any<SurveyResponse>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_UnansweredOptionalGrid_StoresNull()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var grid = GridQuestion(Guid.NewGuid(), survey.Id);
        survey.Questions = [grid];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        SurveyResponse? captured = null;
        _repo.When(r => r.AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
            .Do(ci => captured = ci.Arg<SurveyResponse>());
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            [new SurveyAnswerInput(
                grid.Id, [], null, null,
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal))]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        captured!.Answers.Should().ContainSingle().Which.GridSelections.Should().BeNull();
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_IncompleteRequiredGrid_IsRejected()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var grid = GridQuestion(Guid.NewGuid(), survey.Id, GridSelectionMode.Single);
        grid.IsRequired = true;
        survey.Questions = [grid];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            [new SurveyAnswerInput(
                grid.Id, [], null, null,
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                {
                    ["monday"] = ["morning"],
                })]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Should().BeEquivalentTo([grid.Id]);
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_HiddenQuestionAnswers_AreDropped()
    {
        var gate = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        survey.Questions = new List<SurveyQuestion>
        {
            new() { Id = gate, SurveyId = survey.Id, PageNumber = 1, Order = 1, Type = SurveyQuestionType.SingleChoice },
            // visible only when gate == "yes"
            new()
            {
                Id = hidden, SurveyId = survey.Id, PageNumber = 2, Order = 1, Type = SurveyQuestionType.ShortText,
                ShowIf = new BranchCondition
                {
                    Combine = BranchCombine.All,
                    Clauses = { new BranchClause { QuestionId = gate, Operator = BranchOperator.Is, OptionValues = { "yes" } } },
                },
            },
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        SurveyResponse? captured = null;
        _repo.When(r => r.AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<SurveyResponse>());

        // gate answered "no" → the hidden question's stale answer must be dropped.
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.UserSpecificLink, "en",
            new List<SurveyAnswerInput> { Ans(gate, "no"), TextAns(hidden, "leaked") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        captured.Should().NotBeNull();
        captured!.Answers.Select(a => a.QuestionId).Should().Contain(gate);
        captured.Answers.Select(a => a.QuestionId).Should().NotContain(hidden);
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_StaleUnlockedAnswers_AreDropped()
    {
        // Q1 gates Q2, Q2 gates Q3 — flipping Q1 to "no" must hide Q3 even though Q2's stale
        // answer would still satisfy Q3's condition on its own.
        var q1 = Guid.NewGuid();
        var q2 = Guid.NewGuid();
        var q3 = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, SurveyAudienceType.Team, Guid.NewGuid());
        survey.Questions = new List<SurveyQuestion>
        {
            new() { Id = q1, SurveyId = survey.Id, PageNumber = 1, Order = 1, Type = SurveyQuestionType.SingleChoice },
            new()
            {
                Id = q2, SurveyId = survey.Id, PageNumber = 2, Order = 1, Type = SurveyQuestionType.SingleChoice,
                ShowIf = new BranchCondition
                {
                    Combine = BranchCombine.All,
                    Clauses = { new BranchClause { QuestionId = q1, Operator = BranchOperator.Is, OptionValues = { "yes" } } },
                },
            },
            new()
            {
                Id = q3, SurveyId = survey.Id, PageNumber = 3, Order = 1, Type = SurveyQuestionType.ShortText,
                ShowIf = new BranchCondition
                {
                    Combine = BranchCombine.All,
                    Clauses = { new BranchClause { QuestionId = q2, Operator = BranchOperator.Is, OptionValues = { "vegetarian" } } },
                },
            },
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        SurveyResponse? captured = null;
        _repo.When(r => r.AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<SurveyResponse>());

        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.UserSpecificLink, "en",
            new List<SurveyAnswerInput> { Ans(q1, "no"), Ans(q2, "vegetarian"), TextAns(q3, "leaked") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        captured.Should().NotBeNull();
        captured!.Answers.Select(a => a.QuestionId).Should().BeEquivalentTo([q1]);
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_SubmitInvitationCompleted_ReturnsSubmitted()
    {
        var survey = SurveyForSubmit(out var q1Id, out _);
        var invitation = InvitationFor(survey.Id, Guid.NewGuid());
        invitation.Completed = true;
        _repo.GetInvitationByIdAsync(invitation.Id, Arg.Any<CancellationToken>()).Returns(invitation);
        var submission = new SurveySubmission(
            survey.Id, invitation.Id, null, null,
            ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, "en",
            new List<SurveyAnswerInput> { Ans(q1Id, "yes") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);
        await _repo.DidNotReceive().AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().FinalizeCompletionTrackedResponseAsync(
            Arg.Any<Guid>(),
            Arg.Any<Guid>(),
            Arg.Any<SurveyResponse>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_SubmitNotOpen_ReturnsClosed()
    {
        var survey = SurveyForSubmit(out var q1Id, out _);
        survey.Status = SurveyStatus.Closed;
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            new List<SurveyAnswerInput> { Ans(q1Id, "yes") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Closed);
        await _repo.DidNotReceive().AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_SubmitWindowClosed_ReturnsClosed()
    {
        var survey = SurveyForSubmit(out var q1Id, out _);
        survey.ClosesAt = _clock.GetCurrentInstant() - Duration.FromMinutes(1);
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            new List<SurveyAnswerInput> { Ans(q1Id, "yes") });

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Closed);
        await _repo.DidNotReceive().AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    private Survey SurveyForWizard(out Guid q1Id, out Guid q2Id)
    {
        q1Id = Guid.NewGuid();
        q2Id = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.Questions = new List<SurveyQuestion>
        {
            new()
            {
                Id = q1Id, SurveyId = survey.Id, PageNumber = 1, Order = 1,
                Type = SurveyQuestionType.SingleChoice, IsRequired = true, Prompt = L("Q1"),
                Options =
                [
                    new SurveyQuestionOption { Id = Guid.NewGuid(), QuestionId = q1Id, Order = 1, Value = "yes", Label = L("Yes") },
                ],
            },
            new()
            {
                Id = q2Id, SurveyId = survey.Id, PageNumber = 2, Order = 1,
                Type = SurveyQuestionType.ShortText, Prompt = L("Q2"),
            },
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        return survey;
    }

    // Keep other pages in session; current-page answers arrive in the post.
    private static SurveyWizardState WizardState(Survey survey, SurveySubmission submission) => new()
    {
        SurveyId = submission.SurveyId,
        InvitationId = submission.InvitationId,
        UserId = submission.UserId,
        DraftResponseId = submission.DraftResponseId,
        Anonymity = submission.Anonymity,
        InputMethod = submission.InputMethod,
        Culture = submission.Culture,
        CurrentPage = 1,
        Answers = submission.Answers
            .Where(answer => survey.Questions.Any(question => question.Id == answer.QuestionId && question.PageNumber != 1))
            .ToDictionary(answer => answer.QuestionId.ToString(), answer => new SurveyWizardAnswer
            {
                SelectedOptionValues = [.. answer.SelectedOptionValues],
                TextValue = answer.TextValue,
                RatingValue = answer.RatingValue,
                RankedValue = answer.RankedValue,
                GridSelections = answer.GridSelections?.ToDictionary(
                    pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal)
                    ?? new Dictionary<string, List<string>>(StringComparer.Ordinal),
            }, StringComparer.Ordinal),
    };

    private static SurveyWizardState WizardState(Guid surveyId, Guid? invitationId = null) => new()
    {
        SurveyId = surveyId,
        InvitationId = invitationId,
        Anonymity = ResponseAnonymity.Anonymous,
        InputMethod = SurveyInputMethod.UserSpecificLink,
        Culture = "en",
        CurrentPage = 1,
    };

    [HumansFact]
    public async Task AdvanceWizardAsync_NextPage_Navigates()
    {
        var survey = SurveyForWizard(out var q1Id, out _);
        var invitationId = Guid.NewGuid();
        var state = WizardState(survey.Id, invitationId);

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 1, back: false, [Ans(q1Id, "yes")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.Navigated);
        state.CurrentPage.Should().Be(2);
        state.Answers.Should().ContainKey(q1Id.ToString());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_MissingRequired_StaysOnPage()
    {
        var survey = SurveyForWizard(out var q1Id, out _);
        var state = WizardState(survey.Id);

        var result = await CreateResponses().AdvanceWizardAsync(state, 1, back: false, []);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Should().BeEquivalentTo([q1Id]);
        state.CurrentPage.Should().Be(1);
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_DuplicateQuestionEntries_AreRejected()
    {
        var survey = SurveyForWizard(out var questionId, out _);
        var state = WizardState(survey.Id, Guid.NewGuid());
        state.Answers[questionId.ToString()] = new SurveyWizardAnswer { SelectedOptionValues = ["yes"] };

        var result = await CreateResponses().AdvanceWizardAsync(state, 1, back: false,
            [Ans(questionId, "yes"), Ans(questionId, "no")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.InvalidAnswers.Should().ContainSingle().Which.Should().Be(questionId);
        state.Answers.Should().NotContainKey(questionId.ToString());
        state.CurrentPage.Should().Be(1);
        await _repo.DidNotReceive().AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_DuplicatesOffPage_AreIgnored()
    {
        var survey = SurveyForWizard(out var questionId, out var laterQuestionId);
        var unknownId = Guid.NewGuid();
        var state = WizardState(survey.Id);

        var result = await CreateResponses().AdvanceWizardAsync(state, 1, back: false,
            [Ans(questionId, "yes"), TextAns(laterQuestionId, "first"), TextAns(laterQuestionId, "second"),
             TextAns(unknownId, "first"), TextAns(unknownId, "second")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.Navigated);
        state.CurrentPage.Should().Be(2);
        state.Answers.Should().ContainSingle().Which.Key.Should().Be(questionId.ToString());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_ChoiceAnswer_DropsOtherFields()
    {
        var survey = SurveyForWizard(out var id, out _);
        var state = WizardState(survey.Id);
        var answer = new SurveyAnswerInput(id, ["yes", "yes", "removed"], "irrelevant", 99);

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 1, back: false, [answer]);

        result.Outcome.Should().Be(SurveyWizardOutcome.Navigated);
        var captured = state.Answers[id.ToString()];
        captured.SelectedOptionValues.Should().ContainSingle().Which.Should().Be("yes");
        captured.TextValue.Should().BeNull();
        captured.RatingValue.Should().BeNull();
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_HiddenInvalidAnswers_AreIgnored()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var gateId = Guid.NewGuid();
        var ratingId = Guid.NewGuid();
        var rating = RatingQuestion(ratingId, survey.Id, 2, 1, 5);
        rating.IsRequired = true;
        rating.ShowIf = new BranchCondition
        {
            Clauses = [new BranchClause { QuestionId = gateId, Operator = BranchOperator.Answered }],
        };
        survey.Questions =
        [
            ChoiceQuestion(gateId, survey.Id, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1)),
            rating,
        ];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        SurveyResponse? saved = null;
        _repo.When(repo => repo.AddFinalResponseAsync(
                Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
            .Do(call => saved = call.Arg<SurveyResponse>());
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            [Ans(gateId, "removed"), new SurveyAnswerInput(ratingId, [], null, 99)]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);

        saved!.Answers.Should().ContainSingle().Which.QuestionId.Should().Be(gateId);
        saved.Answers.Single().SelectedOptionValues.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("unknown-choice")]
    [InlineData("text-for-choice")]
    [InlineData("multiple-single-choice")]
    [InlineData("rating-too-low")]
    [InlineData("rating-too-high")]
    public async Task AdvanceWizardAsync_WrongAnswerShape_IsRejected(string violation)
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var id = Guid.NewGuid();
        var isRating = violation.StartsWith("rating", StringComparison.Ordinal);
        var question = isRating
            ? RatingQuestion(id, survey.Id, 1, 1, 5)
            : ChoiceQuestion(id, survey.Id, SurveyQuestionType.SingleChoice, 1,
                ("yes", "Yes", 1), ("no", "No", 2));
        question.IsRequired = true;
        survey.Questions = [question];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var answer = violation switch
        {
            "unknown-choice" => Ans(id, "forged"),
            "text-for-choice" => TextAns(id, "not a choice"),
            "multiple-single-choice" => Ans(id, "yes", "no"),
            "rating-too-low" => new SurveyAnswerInput(id, [], null, 0),
            _ => new SurveyAnswerInput(id, [], null, 6),
        };
        var state = WizardState(survey.Id);

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 1, back: false, [answer]);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Concat(result.InvalidAnswers ?? []).Should().Contain(id);
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(SurveyQuestionType.ShortText, false, 4000)]
    [InlineData(SurveyQuestionType.ShortText, false, 4001)]
    [InlineData(SurveyQuestionType.ShortText, true, 4000)]
    [InlineData(SurveyQuestionType.ShortText, true, 4001)]
    [InlineData(SurveyQuestionType.LongText, false, 4000)]
    [InlineData(SurveyQuestionType.LongText, false, 4001)]
    [InlineData(SurveyQuestionType.LongText, true, 4000)]
    [InlineData(SurveyQuestionType.LongText, true, 4001)]
    public async Task AdvanceWizardAsync_OverlongText_KeepsInput(
        SurveyQuestionType type, bool supplementaryCharacters, int characterCount)
    {
        var survey = SurveyForWizard(out var questionId, out _);
        survey.Questions.Single(q => q.Id == questionId).Type = type;
        var state = WizardState(survey.Id);
        state.Anonymity = ResponseAnonymity.Identified;
        state.DraftResponseId = Guid.NewGuid();
        var text = string.Concat(Enumerable.Repeat(supplementaryCharacters ? "😀" : "x", characterCount));

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 1, back: false, [TextAns(questionId, text)]);

        state.Answers[questionId.ToString()].TextValue.Should().Be(text);
        if (characterCount > 4000)
        {
            result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
            result.InvalidAnswers.Should().ContainSingle().Which.Should().Be(questionId);
            state.CurrentPage.Should().Be(1);
            await _repo.DidNotReceive().SaveDraftAnswersAsync(
                Arg.Any<Guid>(), Arg.Any<IReadOnlyList<SurveyAnswer>>(),
                Arg.Any<SurveyInputMethod>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        }
        else
        {
            result.Outcome.Should().Be(SurveyWizardOutcome.Navigated);
            await _repo.Received(1).SaveDraftAnswersAsync(
                state.DraftResponseId.Value,
                Arg.Is<IReadOnlyList<SurveyAnswer>>(answers => answers.Single().TextValue == text),
                state.InputMethod, state.Culture, Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(SurveyQuestionType.ShortText)]
    [InlineData(SurveyQuestionType.LongText)]
    public async Task AdvanceWizardAsync_OverlongTextSubmit_IsRejected(SurveyQuestionType type)
    {
        var survey = SurveyForWizard(out var questionId, out _);
        survey.Questions.Single(q => q.Id == questionId).Type = type;
        var submission = new SurveySubmission(
            survey.Id, null, null, null,
            ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, "en",
            [TextAns(questionId, new string('x', 4001))]);

        var result = await CreateResponses().AdvanceWizardAsync(
            WizardState(survey, submission), 1, back: false, submission.Answers);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.InvalidAnswers.Should().BeEquivalentTo([questionId]);
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_InvalidRankedAnswer_IsKept()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var questionId = Guid.NewGuid();
        var question = RankedQuestion(questionId, survey.Id);
        question.RankedSettings = RankedQuestionSettings.Default with { AllowEqualRanks = false };
        survey.Questions = [question];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var state = WizardState(survey.Id);
        var ranked = new RankedAnswer([["a", "b"]], []);
        var posted = new SurveyAnswerInput(questionId, [], null, null, null, ranked);

        var result = await CreateResponses().AdvanceWizardAsync(
            state,
            page: 1,
            back: false,
            [posted]);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Should().BeEmpty();
        result.InvalidAnswers.Should().ContainSingle().Which.Should().Be(questionId);
        state.CurrentPage.Should().Be(1);
        state.Answers[questionId.ToString()].RankedValue.Should().BeEquivalentTo(ranked);
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdvanceWizardAsync_ChoiceSchemaChanged_RevalidatesAnswers(bool rating)
    {
        var id = Guid.NewGuid();
        var initial = SurveyWith(SurveyStatus.Open, null, null);
        var reloaded = new Survey
        {
            Id = initial.Id,
            Title = initial.Title,
            DefaultCulture = initial.DefaultCulture,
            Status = SurveyStatus.Open,
        };
        var initialQuestion = rating
            ? RatingQuestion(id, initial.Id, 1, 1, 5)
            : ChoiceQuestion(id, initial.Id, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1));
        var reloadedQuestion = rating
            ? RatingQuestion(id, initial.Id, 1, 1, 3)
            : ChoiceQuestion(id, initial.Id, SurveyQuestionType.SingleChoice, 1, ("no", "No", 1));
        initialQuestion.IsRequired = true;
        reloadedQuestion.IsRequired = true;
        initial.Questions = [initialQuestion];
        reloaded.Questions = [reloadedQuestion];
        _repo.GetByIdAsync(initial.Id, Arg.Any<CancellationToken>()).Returns(initial, reloaded);
        var state = WizardState(initial.Id);
        var answer = rating ? new SurveyAnswerInput(id, [], null, 4) : Ans(id, "yes");

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 1, back: false, [answer]);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Concat(result.InvalidAnswers ?? []).Should().Contain(id);
        state.CurrentPage.Should().Be(1);
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_LastVisiblePage_Submits()
    {
        var survey = SurveyForWizard(out var q1Id, out var q2Id);
        var state = WizardState(survey.Id);
        state.Answers[q1Id.ToString()] = new SurveyWizardAnswer { SelectedOptionValues = ["yes"] };
        state.CurrentPage = 2;
        SurveyResponse? captured = null;
        _repo.When(r => r.AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>()))
             .Do(ci => captured = ci.Arg<SurveyResponse>());

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 2, back: false, [TextAns(q2Id, "done")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);
        captured.Should().NotBeNull();
        captured!.Anonymity.Should().Be(ResponseAnonymity.Anonymous);
        captured.Answers.Select(a => a.QuestionId).Should().BeEquivalentTo([q1Id, q2Id]);
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_TrackedSubmit_CompletesInvitation()
    {
        var survey = SurveyForWizard(out var q1Id, out var q2Id);
        var invitationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var state = WizardState(survey.Id, invitationId);
        state.Anonymity = ResponseAnonymity.CompletionTracked;
        state.UserId = userId;
        state.Answers[q1Id.ToString()] = new SurveyWizardAnswer { SelectedOptionValues = ["yes"] };
        state.CurrentPage = 2;

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 2, back: false, [TextAns(q2Id, "done")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);
        await _repo.Received(1).FinalizeCompletionTrackedResponseAsync(
            invitationId, userId, Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_InvitationCompleted_ReturnsSubmitted()
    {
        var survey = SurveyForWizard(out var q1Id, out var q2Id);
        var invitation = InvitationFor(survey.Id, Guid.NewGuid());
        invitation.Completed = true;
        var state = WizardState(survey.Id, invitation.Id);
        state.Anonymity = ResponseAnonymity.CompletionTracked;
        state.UserId = invitation.UserId;
        state.Answers[q1Id.ToString()] = new SurveyWizardAnswer { SelectedOptionValues = ["yes"] };
        state.CurrentPage = 2;
        _repo.GetInvitationByIdAsync(invitation.Id, Arg.Any<CancellationToken>()).Returns(invitation);

        var result = await CreateResponses().AdvanceWizardAsync(
            state, 2, back: false, [TextAns(q2Id, "done")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.Submitted);
        await _repo.DidNotReceive().FinalizeCompletionTrackedResponseAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().AddFinalResponseAsync(Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_NotOpen_ReturnsClosed()
    {
        var survey = SurveyForWizard(out var q1Id, out _);
        survey.Status = SurveyStatus.Closed;
        var state = WizardState(survey.Id);

        var result = await CreateResponses().AdvanceWizardAsync(state, 1, back: false, [Ans(q1Id, "yes")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.Closed);
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_Back_SkipsValidation()
    {
        var survey = SurveyForWizard(out var q1Id, out _);
        var state = WizardState(survey.Id);
        state.Answers[q1Id.ToString()] = new SurveyWizardAnswer { SelectedOptionValues = ["yes"] };
        state.CurrentPage = 2;

        // Back from page 2 with the required q2 (page 2 text) unanswered must not validate.
        var result = await CreateResponses().AdvanceWizardAsync(state, 2, back: true, []);

        result.Outcome.Should().Be(SurveyWizardOutcome.Navigated);
        state.CurrentPage.Should().Be(1);
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_GridAnswer_IsNormalized()
    {
        var gridId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.Questions =
        [
            new SurveyQuestion
            {
                Id = gridId,
                SurveyId = survey.Id,
                PageNumber = 1,
                Order = 1,
                Type = SurveyQuestionType.Grid,
                Prompt = L("Availability"),
                GridSelectionMode = GridSelectionMode.Single,
                GridRows =
                [
                    new SurveyGridRow("monday", L("Monday")),
                    new SurveyGridRow("tuesday", L("Tuesday")),
                ],
                Options =
                [
                    new SurveyQuestionOption
                    {
                        Id = Guid.NewGuid(), QuestionId = gridId, Order = 1,
                        Value = "morning", Label = L("Morning"),
                    },
                    new SurveyQuestionOption
                    {
                        Id = Guid.NewGuid(), QuestionId = gridId, Order = 2,
                        Value = "afternoon", Label = L("Afternoon"),
                    },
                ],
            },
        ];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var state = WizardState(survey.Id);
        var posted = new SurveyAnswerInput(
            gridId, [], null, null,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["monday"] = ["morning", "afternoon", "morning"],
                ["tuesday"] = ["invalid", "afternoon"],
                ["unknown-row"] = ["morning"],
            });

        await CreateResponses().AdvanceWizardAsync(
            state, 1, back: true, [posted]);

        var captured = state.Answers[gridId.ToString()].GridSelections;
        captured.Keys.Should().BeEquivalentTo("monday", "tuesday");
        captured["monday"].Should().ContainSingle().Which.Should().Be("morning");
        captured["tuesday"].Should().ContainSingle().Which.Should().Be("afternoon");
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_GridSchemaChanged_RevalidatesGrid()
    {
        var gridId = Guid.NewGuid();
        var finalId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var grid = GridQuestion(gridId, survey.Id, GridSelectionMode.Single);
        grid.PageNumber = 1;
        grid.IsRequired = true;
        survey.Questions =
        [
            grid,
            new SurveyQuestion
            {
                Id = finalId,
                SurveyId = survey.Id,
                PageNumber = 2,
                Order = 1,
                Type = SurveyQuestionType.ShortText,
                Prompt = L("Final"),
            },
        ];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var state = WizardState(survey.Id);
        state.CurrentPage = 2;
        state.Answers[gridId.ToString()] = new SurveyWizardAnswer
        {
            GridSelections = new Dictionary<string, List<string>>(StringComparer.Ordinal)
            {
                ["monday"] = ["morning"],
                ["removed-row"] = ["morning"],
            },
        };

        var result = await CreateResponses().AdvanceWizardAsync(
            state,
            page: 2,
            back: false,
            [TextAns(finalId, "Done")]);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Should().ContainSingle().Which.Should().Be(gridId);
        state.CurrentPage.Should().Be(1);
        state.Answers[gridId.ToString()].GridSelections.Keys.Should().ContainSingle().Which.Should().Be("monday");
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_DefinitionReloaded_IsRevalidated()
    {
        var gridId = Guid.NewGuid();
        var initial = SurveyWith(SurveyStatus.Open, null, null);
        var initialGrid = GridQuestion(gridId, initial.Id, GridSelectionMode.Single);
        initialGrid.IsRequired = true;
        initialGrid.GridRows = [new SurveyGridRow("monday", L("Monday"))];
        initial.Questions = [initialGrid];

        var reloaded = new Survey
        {
            Id = initial.Id,
            Title = initial.Title,
            DefaultCulture = initial.DefaultCulture,
            Status = SurveyStatus.Open,
        };
        var reloadedGrid = GridQuestion(gridId, reloaded.Id, GridSelectionMode.Single);
        reloadedGrid.IsRequired = true;
        reloaded.Questions = [reloadedGrid];
        _repo.GetByIdAsync(initial.Id, Arg.Any<CancellationToken>())
            .Returns(initial, reloaded);

        var state = WizardState(initial.Id);
        var posted = new SurveyAnswerInput(
            gridId, [], null, null,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["monday"] = ["morning"],
            });

        var result = await CreateResponses().AdvanceWizardAsync(
            state,
            page: 1,
            back: false,
            [posted]);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Should().ContainSingle().Which.Should().Be(gridId);
        state.CurrentPage.Should().Be(1);
        state.Answers[gridId.ToString()].GridSelections.Keys
            .Should().ContainSingle().Which.Should().Be("monday");
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("deadline", (int)SurveyWizardOutcome.Closed)]
    [InlineData("missing", (int)SurveyWizardOutcome.NotFound)]
    [InlineData("eligibility", (int)SurveyWizardOutcome.Ineligible)]
    [InlineData("identity", (int)SurveyWizardOutcome.Ineligible)]
    public async Task AdvanceWizardAsync_FinalGateRefusal_SkipsFinalizing(
        string refusal, int expectedValue)
    {
        var expected = (SurveyWizardOutcome)expectedValue;
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.Questions = [ChoiceQuestion(Guid.NewGuid(), survey.Id, SurveyQuestionType.SingleChoice, 0)];
        survey.ClosesAt = _clock.GetCurrentInstant() + Duration.FromMinutes(1);
        var actor = Guid.NewGuid();
        var state = WizardState(survey.Id);
        if (refusal is "eligibility" or "identity")
        {
            survey.IsAsociadoVote = true;
            state.UserId = actor;
            if (string.Equals(refusal, "eligibility", StringComparison.Ordinal))
            {
                state.Anonymity = ResponseAnonymity.CompletionTracked;
                state.InvitationId = Guid.NewGuid();
                _userService.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
                    new ValueTask<UserInfo?>(Asociado(actor)),
                    new ValueTask<UserInfo?>(UserWithLastSignIn(actor, null, UserState.Suspended)));
            }
            else
                _userService.GetUserInfoAsync(actor, Arg.Any<CancellationToken>()).Returns(
                    new ValueTask<UserInfo?>(Asociado(actor)));
        }
        var loads = 0;
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++loads > 1)
            {
                if (string.Equals(refusal, "missing", StringComparison.Ordinal)) return null;
                if (string.Equals(refusal, "deadline", StringComparison.Ordinal)) _clock.Advance(Duration.FromMinutes(2));
            }
            return survey;
        });

        var logger = Substitute.For<ILogger<SurveyResponseService>>();
        var result = await CreateResponses(logger).AdvanceWizardAsync(state, 1, false, []);

        result.Outcome.Should().Be(expected);
        var log = logger.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        log[0].Should().Be(LogLevel.Warning);
        log[3].Should().BeNull();
        log[2]!.ToString().Should().Contain(survey.Id.ToString()).And.Contain(expected.ToString());
        _repo.ReceivedCalls().Should().NotContain(call =>
            call.GetMethodInfo().Name == nameof(ISurveyRepository.AddFinalResponseAsync)
            || call.GetMethodInfo().Name == nameof(ISurveyRepository.FinalizeIdentifiedResponseAsync)
            || call.GetMethodInfo().Name == nameof(ISurveyRepository.FinalizeCompletionTrackedResponseAsync));
    }

    [HumansFact]
    public async Task AdvanceWizardAsync_RankedInvalidAfterReload_IsReported()
    {
        var questionId = Guid.NewGuid();
        var initial = SurveyWith(SurveyStatus.Open, null, null);
        var initialRanked = RankedQuestion(questionId, initial.Id);
        initialRanked.RankedSettings = RankedQuestionSettings.Default with { AllowEqualRanks = true };
        initial.Questions = [initialRanked];

        var reloaded = SurveyWith(SurveyStatus.Open, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(reloaded, initial.Id);
        var reloadedRanked = RankedQuestion(questionId, reloaded.Id);
        reloadedRanked.RankedSettings = RankedQuestionSettings.Default with { AllowEqualRanks = false };
        reloaded.Questions = [reloadedRanked];
        _repo.GetByIdAsync(initial.Id, Arg.Any<CancellationToken>())
            .Returns(initial, reloaded);

        var state = WizardState(initial.Id);
        var ranked = new RankedAnswer([["a", "b"]], []);
        var posted = new SurveyAnswerInput(questionId, [], null, null, null, ranked);

        var result = await CreateResponses().AdvanceWizardAsync(
            state,
            page: 1,
            back: false,
            [posted]);

        result.Outcome.Should().Be(SurveyWizardOutcome.ValidationFailed);
        result.MissingRequired.Should().BeEmpty();
        result.InvalidAnswers.Should().ContainSingle().Which.Should().Be(questionId);
        state.CurrentPage.Should().Be(1);
        state.Answers[questionId.ToString()].RankedValue.Should().BeEquivalentTo(ranked);
        await _repo.DidNotReceive().AddFinalResponseAsync(
            Arg.Any<SurveyResponse>(), Arg.Any<CancellationToken>());
    }

    private static SurveyQuestion ChoiceQuestion(Guid id, Guid surveyId, SurveyQuestionType type, int order, params (string Value, string Label, int Order)[] opts) => new()
    {
        Id = id,
        SurveyId = surveyId,
        PageNumber = 1,
        Order = order,
        Type = type,
        Prompt = L($"Q{order.ToString(System.Globalization.CultureInfo.InvariantCulture)}"),
        Options = [.. opts.Select(o => new SurveyQuestionOption { Id = Guid.NewGuid(), QuestionId = id, Order = o.Order, Value = o.Value, Label = L(o.Label) })],
    };

    private static SurveyQuestion RatingQuestion(Guid id, Guid surveyId, int order, int min, int max) => new()
    {
        Id = id,
        SurveyId = surveyId,
        PageNumber = 1,
        Order = order,
        Type = SurveyQuestionType.Rating,
        Prompt = L($"Q{order.ToString(System.Globalization.CultureInfo.InvariantCulture)}"),
        RatingMin = min,
        RatingMax = max,
    };

    private static SurveyQuestion TextQuestion(Guid id, Guid surveyId, int order) => new()
    {
        Id = id,
        SurveyId = surveyId,
        PageNumber = 1,
        Order = order,
        Type = SurveyQuestionType.ShortText,
        Prompt = L($"Q{order.ToString(System.Globalization.CultureInfo.InvariantCulture)}"),
    };

    private static SurveyResponse SubmittedResponse(
        Guid surveyId, ResponseAnonymity anonymity, SurveyInputMethod inputMethod, Instant submittedAt,
        Guid? userId, params SurveyAnswer[] answers) => new()
        {
            Id = Guid.NewGuid(),
            SurveyId = surveyId,
            UserId = userId,
            Anonymity = anonymity,
            InputMethod = inputMethod,
            SubmittedAt = submittedAt,
            Answers = [.. answers],
        };

    private static SurveyAnswer ChoiceAnswer(Guid questionId, params string[] values) =>
        new() { Id = Guid.NewGuid(), QuestionId = questionId, SelectedOptionValues = [.. values] };

    private static SurveyAnswer RatingAnswer(Guid questionId, int value) =>
        new() { Id = Guid.NewGuid(), QuestionId = questionId, RatingValue = value };

    private static SurveyAnswer TextAnswer(Guid questionId, string? text) =>
        new() { Id = Guid.NewGuid(), QuestionId = questionId, TextValue = text };

    private static SurveyQuestion RankedQuestion(Guid id, Guid surveyId) => new()
    {
        Id = id,
        SurveyId = surveyId,
        PageNumber = 1,
        Order = 1,
        Type = SurveyQuestionType.RankedChoice,
        Prompt = L("Rank dates"),
        IsRequired = true,
        RankedSettings = RankedQuestionSettings.Default with { AllowReject = true },
        Options =
        [
            new SurveyQuestionOption
            {
                Id = Guid.NewGuid(), QuestionId = id, Order = 1, Value = "a", Label = L("A"),
            },
            new SurveyQuestionOption
            {
                Id = Guid.NewGuid(), QuestionId = id, Order = 2, Value = "b", Label = L("B"),
            },
            new SurveyQuestionOption
            {
                Id = Guid.NewGuid(), QuestionId = id, Order = 3, Value = "c", Label = L("C"),
            },
        ],
    };

    private static SurveyAnswer RankedAnswerFor(
        Guid questionId,
        IReadOnlyList<IReadOnlyList<string>> groups,
        params string[] rejected) =>
        new()
        {
            Id = Guid.NewGuid(),
            QuestionId = questionId,
            RankedValue = new RankedAnswer(groups, rejected),
        };

    private static SurveyQuestion GridQuestion(Guid id, Guid surveyId, GridSelectionMode mode = GridSelectionMode.Multiple) => new()
    {
        Id = id,
        SurveyId = surveyId,
        PageNumber = 1,
        Order = 1,
        Type = SurveyQuestionType.Grid,
        Prompt = L("Availability"),
        GridSelectionMode = mode,
        GridRows =
        [
            new SurveyGridRow("monday", L("Monday")),
            new SurveyGridRow("tuesday", L("Tuesday")),
        ],
        Options =
        [
            new SurveyQuestionOption
            {
                Id = Guid.NewGuid(), QuestionId = id, Order = 1,
                Value = "morning", Label = L("Morning"),
            },
            new SurveyQuestionOption
            {
                Id = Guid.NewGuid(), QuestionId = id, Order = 2,
                Value = "afternoon", Label = L("Afternoon"),
            },
        ],
    };

    private static SurveyAnswer GridAnswer(
        Guid questionId,
        params (string Row, string[] Columns)[] selections) =>
        new()
        {
            Id = Guid.NewGuid(),
            QuestionId = questionId,
            GridSelections = selections.ToDictionary(
                selection => selection.Row,
                selection => selection.Columns.ToList(),
                StringComparer.Ordinal),
        };

    private SurveyInvitation SentInvitation(Guid surveyId, bool completed, bool sent = true) => new()
    {
        Id = Guid.NewGuid(),
        SurveyId = surveyId,
        UserId = Guid.NewGuid(),
        CreatedAt = _clock.GetCurrentInstant(),
        SentAt = sent ? _clock.GetCurrentInstant() : null,
        Completed = completed,
    };

    [HumansFact]
    public async Task GetResultsAsync_SurveyMissing_ReturnsNull()
    {
        _repo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Survey?)null);

        var result = await CreateResults().GetResultsAsync(Guid.NewGuid());

        result.Should().BeNull();
    }

    [HumansFact]
    public async Task Results_InformationItems_AreOmitted()
    {
        var surveyId = Guid.NewGuid();
        var informationId = Guid.NewGuid();
        var answerId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions =
        [
            new SurveyQuestion
            {
                Id = informationId,
                SurveyId = surveyId,
                PageNumber = 1,
                Order = 0,
                Type = SurveyQuestionType.Information,
                Prompt = L("Forecast"),
                HelpText = L("Context"),
            },
            TextQuestion(answerId, surveyId, 1),
        ];
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns([]);

        var results = await CreateResults().GetResultsAsync(
            surveyId);
        var export = await CreateResults().GetResponseExportAsync(
            surveyId);

        results!.Questions.Should().ContainSingle().Which.QuestionId.Should().Be(answerId);
        export!.Questions.Should().ContainSingle().Which.QuestionId.Should().Be(answerId);
    }

    [HumansFact]
    public async Task CreateAsync_UntitledQuestion_IsRejected()
    {
        var result = await CreateService().CreateAsync(
            Input(Q(" ", SurveyQuestionType.ShortText, 1, 1)));

        result.Error!.Key.Should().Be("Surveys_Validation_PromptRequired");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetResultsAsync_FollowUp_GroupsTextByParentChoice()
    {
        var surveyId = Guid.NewGuid();
        var choiceId = Guid.NewGuid();
        var whyId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        var why = TextQuestion(whyId, surveyId, 2);
        why.ShowIf = new BranchCondition
        {
            Clauses = [new BranchClause { QuestionId = choiceId, Operator = BranchOperator.Is, OptionValues = ["no", "maybe"] }],
        };
        survey.Questions = new List<SurveyQuestion>
        {
            ChoiceQuestion(choiceId, surveyId, SurveyQuestionType.SingleChoice, 1,
                ("yes", "Yes", 1), ("no", "No", 2), ("maybe", "Maybe", 3)),
            why,
        };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        var now = _clock.GetCurrentInstant();
        SurveyResponse Answer(string choice, string text) => SubmittedResponse(surveyId, ResponseAnonymity.Anonymous,
            SurveyInputMethod.Slug, now, null, TextAnswer(whyId, text), ChoiceAnswer(choiceId, choice));
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse> { Answer("maybe", "unsure"), Answer("no", "too dear"), Answer("no", "later") });

        var result = await CreateResults().GetResultsAsync(surveyId);

        var followUp = result!.Questions.Single(q => q.QuestionId == whyId);
        followUp.FollowUpOf.Should().Be(choiceId);
        followUp.AskedWhen.Should().Equal("No", "Maybe");
        followUp.FreeTextByParentChoice.Select(g => (g.Label, string.Join('|', g.Texts)))
            .Should().Equal(("No", "too dear|later"), ("Maybe", "unsure"));
    }

    [HumansFact]
    public async Task CreateAsync_CommentOnUnknownOption_IsRejected()
    {
        var choice = Q("Agree?", SurveyQuestionType.SingleChoice, 1, 1, new OptionInput(null, 0, "yes", L("Yes")));
        var question = choice with { Comment = new SurveyCommentSettings(LocalizedText.Empty, ["no"]) };

        var result = await CreateService().CreateAsync(Input(question));

        result.Error!.Key.Should().Be("Surveys_Validation_CommentOptionUnknown");
    }

    [HumansFact]
    public async Task GetResultsAsync_ChoiceComments_GroupByChoice()
    {
        var surveyId = Guid.NewGuid();
        var choiceId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        var choice = ChoiceQuestion(choiceId, surveyId, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1), ("no", "No", 2));
        choice.Comment = new SurveyCommentSettings(LocalizedText.Empty, []);
        survey.Questions = new List<SurveyQuestion> { choice };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        var now = _clock.GetCurrentInstant();
        SurveyResponse Answer(string value, string? text)
        {
            var answer = ChoiceAnswer(choiceId, value);
            answer.TextValue = text;
            return SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null, answer);
        }
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse> { Answer("no", "too dear"), Answer("yes", "fine"), Answer("yes", null) });

        var result = await CreateResults().GetResultsAsync(surveyId);

        result!.Questions.Single().FreeTextByParentChoice.Select(g => (g.Label, string.Join('|', g.Texts)))
            .Should().Equal(("Yes", "fine"), ("No", "too dear"));
    }

    [HumansFact]
    public async Task GetResultsAsync_RespondentAnswers_FollowSurveyOrder()
    {
        var surveyId = Guid.NewGuid();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion> { TextQuestion(secondId, surveyId, 2), TextQuestion(firstId, surveyId, 1) };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse>
            {
                SubmittedResponse(surveyId, ResponseAnonymity.Identified, SurveyInputMethod.Slug, _clock.GetCurrentInstant(),
                    Guid.NewGuid(), TextAnswer(secondId, "b"), TextAnswer(firstId, "a")),
            });

        var result = await CreateResults().GetResultsAsync(surveyId);

        result!.IdentifiedRespondents.Single().Answers.Select(a => a.QuestionId).Should().Equal(firstId, secondId);
    }

    [HumansFact]
    public async Task GetResultsAsync_SubmittedResponses_AreAggregated()
    {
        var surveyId = Guid.NewGuid();
        var choiceId = Guid.NewGuid();
        var ratingId = Guid.NewGuid();
        var textId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>
        {
            ChoiceQuestion(choiceId, surveyId, SurveyQuestionType.SingleChoice, 1,
                ("maybe", "Maybe", 3), ("yes", "Yes", 1), ("no", "No", 2)),
            RatingQuestion(ratingId, surveyId, 2, 1, 5),
            TextQuestion(textId, surveyId, 3),
        };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var now = _clock.GetCurrentInstant();
        var responses = new List<SurveyResponse>
        {
            // Identified, link
            SubmittedResponse(surveyId, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink, now, Guid.NewGuid(),
                ChoiceAnswer(choiceId, "yes"), RatingAnswer(ratingId, 5), TextAnswer(textId, "great")),
            // CompletionTracked, link
            SubmittedResponse(surveyId, ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, now, null,
                ChoiceAnswer(choiceId, "yes"), RatingAnswer(ratingId, 3), TextAnswer(textId, "ok")),
            // Anonymous, slug — empty/null text dropped
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                ChoiceAnswer(choiceId, "no"), RatingAnswer(ratingId, 1), TextAnswer(textId, "")),
        };
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(responses);
        _repo.GetInvitationsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation>
            {
                SentInvitation(surveyId, completed: true),
                SentInvitation(surveyId, completed: true),
                SentInvitation(surveyId, completed: false),
                SentInvitation(surveyId, completed: false),
                // A logged-in public participant can have a completed ledger row without
                // ever joining the invited pool.
                SentInvitation(surveyId, completed: true, sent: false),
            });
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var result = await CreateResults().GetResultsAsync(surveyId);

        result.Should().NotBeNull();
        result.ResponseCount.Should().Be(3);
        result.InvitedCount.Should().Be(4);
        // Identified + CompletionTracked invited completions count; the Anonymous
        // response and completed unsent public participation row do not.
        result.ResponseRate.Should().BeApproximately(2d / 4d, 0.0001);

        var choice = result.Questions.Single(q => q.QuestionId == choiceId);
        result.Questions.Select(question => (question.QuestionId, question.PageNumber, question.Order))
            .Should().BeEquivalentTo([(choiceId, 1, 1), (ratingId, 1, 2), (textId, 1, 3)]);
        choice.OptionCounts.Should().HaveCount(3);
        choice.OptionCounts.Select(o => (o.Value, o.Order)).Should().BeEquivalentTo(
            [("yes", 1), ("no", 2), ("maybe", 3)]);
        choice.OptionCounts.Single(o => string.Equals(o.Value, "yes", StringComparison.Ordinal)).Count.Should().Be(2);
        choice.OptionCounts.Single(o => string.Equals(o.Value, "no", StringComparison.Ordinal)).Count.Should().Be(1);
        var maybe = choice.OptionCounts.Single(o => string.Equals(o.Value, "maybe", StringComparison.Ordinal));
        maybe.Count.Should().Be(0);
        maybe.Percent.Should().Be(0);
        choice.OptionCounts.Single(o => string.Equals(o.Value, "yes", StringComparison.Ordinal)).Percent
            .Should().BeApproximately(200d / 3d, 0.0001);

        var rating = result.Questions.Single(q => q.QuestionId == ratingId);
        rating.RatingAverage.Should().BeApproximately((5 + 3 + 1) / 3d, 0.0001);
        rating.RatingDistribution.Select(b => b.Value).Should().ContainInOrder(1, 2, 3, 4, 5);
        rating.RatingDistribution.Single(b => b.Value == 1).Count.Should().Be(1);
        rating.RatingDistribution.Single(b => b.Value == 2).Count.Should().Be(0);
        rating.RatingDistribution.Single(b => b.Value == 5).Count.Should().Be(1);

        var text = result.Questions.Single(q => q.QuestionId == textId);
        text.FreeTextAnswers.Should().BeEquivalentTo(["great", "ok"]);
    }

    [HumansTheory]
    [InlineData(null, null, null, 1, 5)]
    [InlineData(null, null, 3, 1, 5)]
    [InlineData(2, null, 3, 2, 5)]
    [InlineData(null, 4, 3, 1, 4)]
    public async Task GetResultsAsync_OmittedRatingBounds_UseDefaults(
        int? min, int? max, int? answer, int expectedMin, int expectedMax)
    {
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        var questionId = Guid.NewGuid();
        var question = RatingQuestion(questionId, survey.Id, 1, 1, 5);
        question.RatingMin = min;
        question.RatingMax = max;
        survey.Questions = [question];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(
            answer is { } value
                ? new List<SurveyResponse>
                {
                    SubmittedResponse(survey.Id, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug,
                        _clock.GetCurrentInstant(), null, RatingAnswer(questionId, value)),
                }
                : new List<SurveyResponse>());

        var result = await CreateResults().GetResultsAsync(survey.Id);

        var rating = result!.Questions.Should().ContainSingle().Which;
        rating.RatingDistribution.Select(bucket => bucket.Value)
            .Should().Equal(Enumerable.Range(expectedMin, expectedMax - expectedMin + 1));
        rating.RatingDistribution.Select(bucket => bucket.Count)
            .Should().Equal(Enumerable.Range(expectedMin, expectedMax - expectedMin + 1)
                .Select(bucketValue => answer == bucketValue ? 1 : 0));
        rating.RatingAverage.Should().Be(answer);
    }

    [HumansTheory]
    [InlineData(int.MaxValue - 1, int.MaxValue)]
    [InlineData(int.MinValue, int.MinValue + 1)]
    public async Task GetResultsAsync_RatingAtIntegerBounds_IsHandled(int min, int max)
    {
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        var questionId = Guid.NewGuid();
        survey.Questions = [RatingQuestion(questionId, survey.Id, 1, min, max)];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(
            new List<SurveyResponse>
            {
                SubmittedResponse(survey.Id, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug,
                    _clock.GetCurrentInstant(), null, RatingAnswer(questionId, max)),
            });

        var result = await CreateResults().GetResultsAsync(survey.Id);

        var rating = result!.Questions.Should().ContainSingle().Which;
        rating.RatingDistribution.Select(bucket => bucket.Value).Should().Equal(min, max);
        rating.RatingDistribution.Select(bucket => bucket.Count).Should().Equal(0, 1);
        rating.RatingAverage.Should().Be(max);
    }

    [HumansFact]
    public async Task GetResultsAsync_Grid_AggregatesCellsPerRow()
    {
        var surveyId = Guid.NewGuid();
        var gridId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = [GridQuestion(gridId, surveyId)];
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        var now = _clock.GetCurrentInstant();
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(
            [
                SubmittedResponse(
                    surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                    GridAnswer(gridId, ("monday", ["morning", "afternoon"]), ("tuesday", ["afternoon"]))),
                SubmittedResponse(
                    surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                    GridAnswer(gridId, ("monday", ["morning"]))),
            ]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var result = await CreateResults().GetResultsAsync(surveyId);

        var grid = result!.Questions.Should().ContainSingle().Subject.Grid!;
        grid.Mode.Should().Be(GridSelectionMode.Multiple);
        var monday = grid.Rows.Single(row => string.Equals(row.Value, "monday", StringComparison.Ordinal));
        monday.Cells.Single(cell => string.Equals(cell.ColumnValue, "morning", StringComparison.Ordinal)).Count.Should().Be(2);
        monday.Cells.Single(cell => string.Equals(cell.ColumnValue, "morning", StringComparison.Ordinal)).Percent.Should().Be(100);
        monday.Cells.Single(cell => string.Equals(cell.ColumnValue, "afternoon", StringComparison.Ordinal)).Percent.Should().Be(50);
        var tuesday = grid.Rows.Single(row => string.Equals(row.Value, "tuesday", StringComparison.Ordinal));
        tuesday.Cells.Single(cell => string.Equals(cell.ColumnValue, "afternoon", StringComparison.Ordinal)).Percent.Should().Be(100);
    }

    [HumansFact]
    public async Task GetResultsAsync_Percent_UsesQuestionRespondents()
    {
        // Branched/optional questions aren't seen by everyone: the percent base must be the
        // respondents who answered THIS question, not all submissions.
        var surveyId = Guid.NewGuid();
        var choiceId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>
        {
            ChoiceQuestion(choiceId, surveyId, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1), ("no", "No", 2)),
        };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var now = _clock.GetCurrentInstant();
        var responses = new List<SurveyResponse>
        {
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                ChoiceAnswer(choiceId, "yes")),
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                ChoiceAnswer(choiceId, "no")),
            // Never saw the question (hidden by branching) — no answer row for it.
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null),
        };
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(responses);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var result = await CreateResults().GetResultsAsync(surveyId);

        var choice = result!.Questions.Single(q => q.QuestionId == choiceId);
        // 2 answered → "yes" is 1 of 2 = 50%, not 1 of 3 ≈ 33%.
        choice.OptionCounts.Single(o => string.Equals(o.Value, "yes", StringComparison.Ordinal)).Percent
            .Should().BeApproximately(50d, 0.0001);
    }

    [HumansFact]
    public async Task GetScopedResultsAsync_Filter_KeepsParticipationUnfiltered()
    {
        var surveyId = Guid.NewGuid();
        var choiceId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>
        {
            ChoiceQuestion(choiceId, surveyId, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1), ("no", "No", 2)),
        };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var now = _clock.GetCurrentInstant();
        var identifiedUser = Guid.NewGuid();
        var responses = new List<SurveyResponse>
        {
            SubmittedResponse(surveyId, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink, now, identifiedUser,
                ChoiceAnswer(choiceId, "yes")),
            SubmittedResponse(surveyId, ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, now, null,
                ChoiceAnswer(choiceId, "yes")),
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                ChoiceAnswer(choiceId, "no")),
        };
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(responses);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [identifiedUser] = UserInfoWithName(identifiedUser, "Sparkle") }));

        var service = CreateResults();
        var combined = await service.GetScopedResultsAsync(
            surveyId, SurveyResultsScope.Combined);
        var unique = await service.GetScopedResultsAsync(
            surveyId, SurveyResultsScope.Unique);
        var anonymous = await service.GetScopedResultsAsync(
            surveyId, SurveyResultsScope.Anonymous);

        combined.Should().NotBeNull();
        combined.SelectedResponseCount.Should().Be(3);
        combined.Results.ResponseCount.Should().Be(3);
        var combinedChoice = combined.Results.Questions.Single(q => q.QuestionId == choiceId);
        combinedChoice.OptionCounts.Single(o => string.Equals(o.Value, "yes", StringComparison.Ordinal)).Count.Should().Be(2);
        combinedChoice.OptionCounts.Single(o => string.Equals(o.Value, "no", StringComparison.Ordinal)).Count.Should().Be(1);

        unique!.SelectedResponseCount.Should().Be(2);
        var uniqueChoice = unique.Results.Questions.Single(q => q.QuestionId == choiceId);
        uniqueChoice.OptionCounts.Single(o => string.Equals(o.Value, "yes", StringComparison.Ordinal)).Count.Should().Be(2);
        uniqueChoice.OptionCounts.Single(o => string.Equals(o.Value, "no", StringComparison.Ordinal)).Count.Should().Be(0);

        anonymous!.SelectedResponseCount.Should().Be(1);
        var anonymousChoice = anonymous.Results.Questions.Single(q => q.QuestionId == choiceId);
        anonymousChoice.OptionCounts.Single(o => string.Equals(o.Value, "yes", StringComparison.Ordinal)).Count.Should().Be(0);
        anonymousChoice.OptionCounts.Single(o => string.Equals(o.Value, "no", StringComparison.Ordinal)).Count.Should().Be(1);

        // Participation and the Identified drill-down remain combined in every scope.
        anonymous.Results.ResponseCount.Should().Be(3);
        anonymous.Results.IdentifiedRespondents.Should().ContainSingle();
        var detail = anonymous.Results.IdentifiedRespondents[0];
        detail.UserId.Should().Be(identifiedUser);
        detail.Answers.Should().ContainSingle();
        detail.Answers[0].QuestionId.Should().Be(choiceId);
        detail.Answers[0].SelectedLabels.Should().ContainInOrder("Yes");
    }

    [HumansFact]
    public async Task GetResultsAsync_IdentifiedRespondents_KeepMetadata()
    {
        var surveyId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>();
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var now = _clock.GetCurrentInstant();
        var earlierUser = Guid.NewGuid();
        var laterUser = Guid.NewGuid();
        var laterResponse = SubmittedResponse(surveyId, ResponseAnonymity.Identified,
            SurveyInputMethod.UserSpecificLink, now, laterUser);
        var earlierResponse = SubmittedResponse(surveyId, ResponseAnonymity.Identified,
            SurveyInputMethod.UserSpecificLink, now - Duration.FromMinutes(5), earlierUser);
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse> { laterResponse, earlierResponse });

        var result = await CreateResults().GetResultsAsync(surveyId);

        result!.IdentifiedRespondents.Select(respondent =>
                (respondent.ResponseId, respondent.UserId, respondent.SubmittedAt))
            .Should().BeEquivalentTo([
                (earlierResponse.Id, earlierUser, earlierResponse.SubmittedAt),
                (laterResponse.Id, laterUser, laterResponse.SubmittedAt),
            ]);
    }

    [HumansFact]
    public async Task GetResultsAsync_Funnel_UsesStartedCounts()
    {
        var surveyId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>();
        survey.PublicStartedCount = 9;
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var now = _clock.GetCurrentInstant();
        var responses = new List<SurveyResponse>
        {
            SubmittedResponse(surveyId, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink, now, Guid.NewGuid()),
            SubmittedResponse(surveyId, ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, now, null),
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null),
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null),
        };
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(responses);
        _repo.GetInvitationsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns([.. Enumerable.Range(0, 10).Select(index => new SurveyInvitation
            {
                Id = Guid.NewGuid(),
                SurveyId = surveyId,
                UserId = Guid.NewGuid(),
                SentAt = _clock.GetCurrentInstant(),
                Started = index < 7,
            })]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var result = await CreateResults().GetResultsAsync(surveyId);

        result.Should().NotBeNull();
        result.Funnel.LinkStarted.Should().Be(7);
        result.Funnel.LinkFinished.Should().Be(2);   // Identified + CompletionTracked via link
        result.Funnel.SlugStarted.Should().Be(9);
        result.Funnel.SlugFinished.Should().Be(2);   // two anonymous slug responses
    }

    [HumansFact]
    public async Task GetResponseExportAsync_GroupViewerClosed_IsDenied()
    {
        var member = Guid.NewGuid();
        var group = Guid.NewGuid();
        var survey = StoredSurvey(SurveyStatus.Closed, madeFor: group, makerId: Guid.NewGuid());
        ViewsGroup(member, group);
        ActAs(member, manages: false, sees: false);

        var export = () => CreateResults().GetResponseExportAsync(survey.Id);

        await export.Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceive().GetResponsesForResultsAsync(survey.Id, Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetResponseExportAsync_SurveyMissing_ReturnsNull()
    {
        _repo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Survey?)null);

        var export = await CreateResults().GetResponseExportAsync(Guid.NewGuid());

        export.Should().BeNull();
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetResponseExportAsync_NonIdentifiedRows_HaveNoIdentity()
    {
        var surveyId = Guid.NewGuid();
        var choiceId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>
        {
            ChoiceQuestion(choiceId, surveyId, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1), ("no", "No", 2)),
        };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var now = _clock.GetCurrentInstant();
        var identifiedUser = Guid.NewGuid();
        var responses = new List<SurveyResponse>
        {
            SubmittedResponse(surveyId, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink, now, identifiedUser,
                ChoiceAnswer(choiceId, "yes")),
            SubmittedResponse(surveyId, ResponseAnonymity.CompletionTracked, SurveyInputMethod.UserSpecificLink, now, null,
                ChoiceAnswer(choiceId, "yes")),
            SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                ChoiceAnswer(choiceId, "no")),
        };
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(responses);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo> { [identifiedUser] = UserInfoWithName(identifiedUser, "Sparkle") }));

        var actor = Guid.NewGuid();
        ActAs(actor);
        var export = await CreateResults().GetResponseExportAsync(surveyId);

        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyResponsesExported, "Survey", surveyId,
            "Survey responses exported: 3 rows", actor);
        export.Should().NotBeNull();
        export.Rows.Should().HaveCount(3);   // every tier appears so totals reconcile

        var identified = export.Rows.Single(r => r.Anonymity == ResponseAnonymity.Identified);
        identified.UserId.Should().Be(identifiedUser);
        identified.UserName.Should().Be("Sparkle");

        export.Rows.Where(r => r.Anonymity != ResponseAnonymity.Identified)
            .Should().OnlyContain(r => r.UserId == null && r.UserName == null);
    }

    [HumansFact]
    public async Task GetResponseExportAsync_Questions_OrderByPageThenOrder()
    {
        var surveyId = Guid.NewGuid();
        var multiId = Guid.NewGuid();
        var textId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        // Declared out of order — export must re-order by (page, order). text is page 2, choice page 1.
        var multi = ChoiceQuestion(multiId, surveyId, SurveyQuestionType.MultiChoice, 1, ("a", "Apple", 1), ("b", "Banana", 2));
        var text = TextQuestion(textId, surveyId, 2);
        text.PageNumber = 2;
        survey.Questions = new List<SurveyQuestion> { text, multi };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var now = _clock.GetCurrentInstant();
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse>
            {
                SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, now, null,
                    ChoiceAnswer(multiId, "a", "b"), TextAnswer(textId, "free")),
            });
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var export = await CreateResults().GetResponseExportAsync(surveyId);

        export.Should().NotBeNull();
        export.Questions.Select(q => q.QuestionId).Should().ContainInOrder(multiId, textId);

        var row = export.Rows.Single();
        var multiAnswer = row.Answers.Single(a => a.QuestionId == multiId);
        multiAnswer.SelectedValues.Should().ContainInOrder("a", "b");
        multiAnswer.SelectedLabels.Should().ContainInOrder("Apple", "Banana");

        var textAnswer = row.Answers.Single(a => a.QuestionId == textId);
        textAnswer.TextValue.Should().Be("free");
    }

    [HumansFact]
    public async Task GetResponseExportAsync_Grid_IncludesSchema()
    {
        var surveyId = Guid.NewGuid();
        var gridId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = [GridQuestion(gridId, surveyId)];
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(
            [
                SubmittedResponse(
                    surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug,
                    _clock.GetCurrentInstant(), null,
                    GridAnswer(gridId, ("monday", ["morning", "afternoon"]))),
            ]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var export = await CreateResults().GetResponseExportAsync(surveyId);

        var schema = export!.Questions.Should().ContainSingle().Subject;
        schema.GridSelectionMode.Should().Be(GridSelectionMode.Multiple);
        schema.GridRows!.Select(row => row.Label).Should().ContainInOrder("Monday", "Tuesday");
        var answer = export.Rows.Single().Answers.Single();
        answer.GridSelections!["monday"].Should().ContainInOrder("morning", "afternoon");
        var selection = answer.GridSelectionLabels.Should().ContainSingle().Subject;
        selection.RowValue.Should().Be("monday");
        selection.RowLabel.Should().Be("Monday");
        selection.ColumnValues.Should().ContainInOrder("morning", "afternoon");
        selection.ColumnLabels.Should().ContainInOrder("Morning", "Afternoon");
    }

    [HumansFact]
    public async Task GetResponseExportAsync_Ranked_IncludesRawBallot()
    {
        var surveyId = Guid.NewGuid();
        var questionId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.IsAsociadoVote = true;
        var question = RankedQuestion(questionId, surveyId);
        question.RankedUnavailableOptionValues = ["c"];
        survey.Questions = [question];
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(
            [
                SubmittedResponse(
                    surveyId,
                    ResponseAnonymity.Identified,
                    SurveyInputMethod.UserSpecificLink,
                    _clock.GetCurrentInstant(),
                    Guid.NewGuid(),
                    RankedAnswerFor(questionId, [["a", "b"]], "c")),
            ]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var export = await CreateResults().GetResponseExportAsync(surveyId);

        var schema = export!.Questions.Should().ContainSingle().Subject;
        schema.RankedSettings.Should().Be(new SurveyRankedSettings(true, true, "RankedPairs"));
        schema.RankedUnavailableOptionValues.Should().ContainSingle().Which.Should().Be("c");
        var row = export.Rows.Single();
        row.UserId.Should().BeNull();
        row.UserName.Should().BeNull();
        var ballot = row.Answers.Single().RankedBallot!;
        ballot.RankGroups.Should().ContainSingle()
            .Which.Should().ContainInOrder("a", "b");
        ballot.Rejected.Should().ContainSingle().Which.Should().Be("c");
        await _userService.DidNotReceive().GetUserInfosAsync(
            Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetResponseExportAsync_RemovedGridKeys_AreKept()
    {
        var surveyId = Guid.NewGuid();
        var gridId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = [GridQuestion(gridId, surveyId)];
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(
            [
                SubmittedResponse(
                    surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug,
                    _clock.GetCurrentInstant(), null,
                    GridAnswer(gridId, ("removed-row", ["removed-column"]))),
            ]);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var export = await CreateResults().GetResponseExportAsync(surveyId);

        var answer = export!.Rows.Single().Answers.Single();
        answer.GridSelections!["removed-row"].Should().ContainSingle().Which.Should().Be("removed-column");
        var labels = answer.GridSelectionLabels.Should().ContainSingle().Subject;
        labels.RowLabel.Should().Be("removed-row");
        labels.ColumnLabels.Should().ContainSingle().Which.Should().Be("removed-column");
    }

    [HumansFact]
    public async Task GetResponseExportAsync_Rows_OrderBySubmittedAt()
    {
        var surveyId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>();
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var t0 = _clock.GetCurrentInstant();
        var early = SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, t0, null);
        var late = SubmittedResponse(surveyId, ResponseAnonymity.Anonymous, SurveyInputMethod.Slug, t0 + Duration.FromHours(2), null);
        // Provide them out of chronological order.
        _repo.GetResponsesForResultsAsync(surveyId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse> { late, early });
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo>()));

        var export = await CreateResults().GetResponseExportAsync(surveyId);

        export!.Rows.Select(r => r.ResponseId).Should().ContainInOrder(early.Id, late.Id);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContributeForUserAsync_MergedAccounts_AreIncluded(bool archivedId)
    {
        var survivorId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var requestedId = archivedId ? sourceId : survivorId;
        _userService.GetUserInfoAsync(requestedId, Arg.Any<CancellationToken>())
            .Returns(UserWithLastSignIn(survivorId, null) with { MergedUserIds = [sourceId] });
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        survey.Questions = [TextQuestion(Guid.NewGuid(), survey.Id, 1)];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        foreach (var id in new[] { survivorId, sourceId })
        {
            _repo.GetIdentifiedResponsesForUserAsync(id, Arg.Any<CancellationToken>())
                .Returns(new List<SurveyResponse> { SubmittedResponse(survey.Id, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
                    _clock.GetCurrentInstant(), id, TextAnswer(survey.Questions.Single().Id, id.ToString())), });
            _repo.GetInvitationsForUserAsync(id, Arg.Any<CancellationToken>())
                .Returns(new List<SurveyInvitation> { new()
                {
                    Id = Guid.NewGuid(), SurveyId = survey.Id, UserId = id,
                    CreatedAt = _clock.GetCurrentInstant(), Completed = true,
                }, });
        }
        var authored = SurveyWith(SurveyStatus.Draft, null, null, createdByUserId: survivorId);
        authored.Title = L("Survivor draft");
        _repo.GetSurveysAuthoredByAsync(survivorId, Arg.Any<CancellationToken>()).Returns(new List<Survey> { authored });

        var slices = await CreateService().ContributeForUserAsync(requestedId, CancellationToken.None);

        var json = System.Text.Json.JsonSerializer.Serialize(slices);
        json.Should().Contain(sourceId.ToString()).And.Contain(survivorId.ToString()).And.Contain("Survivor draft");
        var invitations = slices.Single(slice => string.Equals(slice.SectionName, SurveyService.SurveyInvitations, StringComparison.Ordinal));
        System.Text.Json.JsonSerializer.SerializeToElement(invitations.Data).GetArrayLength().Should().Be(2);
        await _repo.DidNotReceive().GetResponsesForResultsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContributeForUserAsync_Responses_IncludeTitleWithAnswers(bool missingDefinition)
    {
        var userId = Guid.NewGuid();
        var surveyId = Guid.NewGuid();
        var choiceId = Guid.NewGuid();
        var textId = Guid.NewGuid();
        var ratingId = Guid.NewGuid();
        var gridId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Title = L("Summer Feedback");
        survey.Questions = new List<SurveyQuestion>
        {
            ChoiceQuestion(choiceId, surveyId, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1), ("no", "No", 2)),
            RatingQuestion(ratingId, surveyId, 2, 1, 5),
            TextQuestion(textId, surveyId, 3),
            GridQuestion(gridId, surveyId),
        };
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(missingDefinition ? null : survey);

        var response = SubmittedResponse(surveyId, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
            _clock.GetCurrentInstant(), userId,
            ChoiceAnswer(choiceId, "yes"), RatingAnswer(ratingId, 4), TextAnswer(textId, "loved it"),
            GridAnswer(gridId, ("removed-row", ["removed-column"])));
        _repo.GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse> { response });
        NoAuthoredSurveys(userId);

        var slices = await CreateService().ContributeForUserAsync(userId, CancellationToken.None);

        var slice = slices.Single(s => string.Equals(
            s.SectionName, SurveyService.SurveyResponses, StringComparison.Ordinal));
        slice.Data.Should().NotBeNull();

        // The payload serialises the user's response (title + answers). Round-trip through JSON to assert shape.
        var json = System.Text.Json.JsonSerializer.Serialize(slice.Data);
        if (missingDefinition)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var row = document.RootElement[0];
            row.GetProperty("Survey").GetString().Should().Be(surveyId.ToString());
            var choice = row.GetProperty("Answers")[0];
            choice.GetProperty("Question").GetString().Should().BeEmpty();
            choice.GetProperty("SelectedLabels")[0].GetString().Should().Be("yes");
        }
        else
        {
            json.Should().Contain("Summer Feedback");
            json.Should().Contain("Yes");
        }
        json.Should().Contain("loved it");   // free-text value
        json.Should().Contain("4");          // rating value
        json.Should().Contain("removed-row");
        json.Should().Contain("removed-column");
    }

    [HumansTheory]
    [InlineData("de", "ES")]
    [InlineData("ca", "CA")]
    public async Task ContributeForUserAsync_Labels_UseSurveyDefault(
        string requestedCulture, string expectedLanguage)
    {
        static LocalizedText Translations(string text) => new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ca"] = "CA " + text,
            ["es"] = "ES " + text,
        });
        var userId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        survey.DefaultCulture = "es";
        survey.Title = Translations("survey");
        var choice = ChoiceQuestion(Guid.NewGuid(), survey.Id, SurveyQuestionType.SingleChoice, 1, ("yes", "Yes", 1));
        var grid = GridQuestion(Guid.NewGuid(), survey.Id);
        var ranked = RankedQuestion(Guid.NewGuid(), survey.Id);
        survey.Questions = [choice, grid, ranked];
        foreach (var question in survey.Questions)
        {
            question.Prompt = Translations("question");
            foreach (var option in question.Options) option.Label = Translations(option.Value);
        }
        grid.GridRows = [new SurveyGridRow("monday", Translations("monday"))];
        var response = SubmittedResponse(survey.Id, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
            _clock.GetCurrentInstant(), userId,
            ChoiceAnswer(choice.Id, "yes"), GridAnswer(grid.Id, ("monday", ["morning"])),
            RankedAnswerFor(ranked.Id, [["a"]], "b"));
        response.Culture = requestedCulture;
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>()).Returns(new List<SurveyResponse> { response });
        NoAuthoredSurveys(userId);

        var slices = await CreateService().ContributeForUserAsync(userId, CancellationToken.None);

        var data = slices.Single(slice => string.Equals(slice.SectionName, SurveyService.SurveyResponses, StringComparison.Ordinal)).Data;
        var row = System.Text.Json.JsonSerializer.SerializeToElement(data)[0];
        var answers = row.GetProperty("Answers");
        using var assertions = new AwesomeAssertions.Execution.AssertionScope();
        row.GetProperty("Culture").GetString().Should().Be(requestedCulture);
        row.GetProperty("Survey").GetString().Should().Be(expectedLanguage + " survey");
        answers[0].GetProperty("Question").GetString().Should().Be(expectedLanguage + " question");
        answers[0].GetProperty("SelectedLabels")[0].GetString().Should().Be(expectedLanguage + " yes");
        var matrix = answers[1].GetProperty("GridSelectionLabels")[0];
        matrix.GetProperty("RowLabel").GetString().Should().Be(expectedLanguage + " monday");
        matrix.GetProperty("ColumnLabels")[0].GetString().Should().Be(expectedLanguage + " morning");
        var ballot = answers[2].GetProperty("RankedBallotLabels");
        ballot.GetProperty("RankGroups")[0][0].GetString().Should().Be(expectedLanguage + " a");
        ballot.GetProperty("Rejected")[0].GetString().Should().Be(expectedLanguage + " b");
    }

    [HumansFact]
    public async Task ContributeForUserAsync_NoIdentifiedResponses_ReturnsEmptySlice()
    {
        var userId = Guid.NewGuid();
        _repo.GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse>());
        NoAuthoredSurveys(userId);

        var slices = await CreateService().ContributeForUserAsync(userId, CancellationToken.None);

        var slice = slices.Single(s => string.Equals(
            s.SectionName, SurveyService.SurveyResponses, StringComparison.Ordinal));
        // Collection sections emit [] (not null) when the user has no records.
        var json = System.Text.Json.JsonSerializer.Serialize(slice.Data);
        json.Should().Be("[]");
    }

    [HumansFact]
    public async Task ContributeForUserAsync_RepoRows_AreOnlySource()
    {
        // The repository query is the gate that excludes CompletionTracked/Anonymous tiers.
        // The contributor must not re-add any other responses — it surfaces exactly the repo result.
        var userId = Guid.NewGuid();
        var surveyId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        typeof(Survey).GetProperty(nameof(Survey.Id))!.SetValue(survey, surveyId);
        survey.Questions = new List<SurveyQuestion>();
        _repo.GetByIdAsync(surveyId, Arg.Any<CancellationToken>()).Returns(survey);

        var one = SubmittedResponse(surveyId, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
            _clock.GetCurrentInstant(), userId);
        _repo.GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse> { one });
        NoAuthoredSurveys(userId);

        var slices = await CreateService().ContributeForUserAsync(userId, CancellationToken.None);

        // The responses slice carries exactly the single response the repo surfaced.
        slices.Single(s => string.Equals(
            s.SectionName, SurveyService.SurveyResponses, StringComparison.Ordinal))
            .Should().NotBeNull();
        await _repo.Received(1).GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().GetResponsesForResultsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ContributeForUserAsync_Author_ExportsAuthoredSurveys()
    {
        var userId = Guid.NewGuid();
        _repo.GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse>());

        var mine = SurveyWith(SurveyStatus.Draft, null, null);
        mine.Title = L("My Draft");
        mine.RejectionNote = "Needs a clearer audience";
        mine.Questions.Add(new SurveyQuestion { Id = Guid.NewGuid(), SurveyId = mine.Id });
        mine.Questions.Add(new SurveyQuestion { Id = Guid.NewGuid(), SurveyId = mine.Id });
        _repo.GetSurveysAuthoredByAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<Survey> { mine });

        var slices = await CreateService().ContributeForUserAsync(userId, CancellationToken.None);

        var slice = slices.Single(s => string.Equals(
            s.SectionName, SurveyService.AuthoredSurveys, StringComparison.Ordinal));
        var json = System.Text.Json.JsonSerializer.Serialize(slice.Data);
        json.Should().Contain("My Draft");
        json.Should().Contain("Needs a clearer audience");
        // The count comes off the Questions graph, so the repository query has to load it —
        // GetSurveysAuthoredByAsync includes Questions for exactly this projection.
        json.Should().Contain("\"QuestionCount\":2");
    }

    [HumansFact]
    public async Task ContributeForUserAsync_NoResponse_ExportsInvitations()
    {
        // The case the responses slice cannot cover: invited, answered under completion tracking
        // (so the response carries no UserId), and the ledger row is the only record of theirs.
        var userId = Guid.NewGuid();
        _repo.GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse>());
        NoAuthoredSurveys(userId);

        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        survey.Title = L("Camp Debrief");
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetInvitationsForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyInvitation>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SurveyId = survey.Id,
                    UserId = userId,
                    CreatedAt = Instant.FromUtc(2026, 6, 1, 9, 0),
                    SentAt = Instant.FromUtc(2026, 6, 1, 9, 5),
                    ReminderSentAt = Instant.FromUtc(2026, 6, 8, 9, 0),
                    Started = true,
                    Completed = true,
                },
            });

        var slices = await CreateService().ContributeForUserAsync(userId, CancellationToken.None);

        var slice = slices.Single(s => string.Equals(
            s.SectionName, SurveyService.SurveyInvitations, StringComparison.Ordinal));
        var json = System.Text.Json.JsonSerializer.Serialize(slice.Data);
        json.Should().Contain("Camp Debrief");
        json.Should().Contain("2026-06-01T09:05");
        json.Should().Contain("2026-06-08T09:00");
        json.Should().Contain("\"Completed\":true");
    }

    [HumansFact]
    public async Task ContributeForUserAsync_ExportedKeys_DeclareErasure()
    {
        var userId = Guid.NewGuid();
        _repo.GetIdentifiedResponsesForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new List<SurveyResponse>());
        NoAuthoredSurveys(userId);

        var service = CreateService();
        var slices = await service.ContributeForUserAsync(userId, CancellationToken.None);

        slices.Select(s => s.SectionName)
            .Should().BeSubsetOf(service.ErasureDeclaration.Keys);
    }

    [HumansFact]
    public async Task EraseForUserAsync_Author_DropsAuthorship()
    {
        var userId = Guid.NewGuid();

        await CreateService().EraseForUserAsync(userId, CancellationToken.None);

        await _repo.Received(1).AnonymizeResponsesForUserAsync(userId, Arg.Any<CancellationToken>());
        await _repo.Received(1).ClearAuthorshipForUserAsync(userId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReassignAsync_AuthoredSurveys_MoveToSurvivor()
    {
        var eliminated = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var now = Instant.FromUtc(2026, 9, 14, 12, 0);

        await CreateService().ReassignAsync(
            eliminated, survivor, Guid.NewGuid(), now, CancellationToken.None);

        // Without this fold the author-scoped index hides the survivor's own surveys from them.
        await _repo.Received(1).ReassignAuthorshipAsync(
            eliminated, survivor, now, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateAsync_RankedChoiceOrdinarySurvey_IsAllowed()
    {
        Survey? captured = null;
        _repo.When(repository => repository.AddAsync(
                Arg.Any<Survey>(),
                Arg.Any<CancellationToken>()))
            .Do(call => captured = call.Arg<Survey>());

        await CreateService().CreateAsync(
            Input(RankedInput()));

        captured.Should().NotBeNull();
        captured!.IsAsociadoVote.Should().BeFalse();
        captured.Questions.Should().ContainSingle()
            .Which.Type.Should().Be(SurveyQuestionType.RankedChoice);
    }

    [HumansFact]
    public async Task CreateAsync_AsociadoVote_NeedsFixedConfiguration()
    {
        var ranked = RankedInput();
        var service = CreateService();

        var anonymousVote = async () => await service.CreateAsync(
            Input(ranked) with
            {
                IsAsociadoVote = true,
                AudienceType = SurveyAudienceType.Asociados,
                AllowAnonymous = true,
            });
        var wrongAudience = async () => await service.CreateAsync(
            Input(ranked) with
            {
                IsAsociadoVote = true,
                AudienceType = SurveyAudienceType.AllActiveMembers,
            });

        var anonymousResult = await anonymousVote();
        anonymousResult.Succeeded.Should().BeFalse();
        anonymousResult.Error!.Key.Should().Be("Surveys_Validation_VoteAnonymity");
        var audienceResult = await wrongAudience();
        audienceResult.Succeeded.Should().BeFalse();
        audienceResult.Error!.Key.Should().Be("Surveys_Validation_VoteAudience");
        await _repo.DidNotReceive().AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());

        Survey? saved = null;
        _repo.When(repo => repo.AddAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
            .Do(call => saved = call.Arg<Survey>());

        await service.CreateAsync(
            Input(ranked) with
            {
                IsAsociadoVote = true,
                AudienceType = SurveyAudienceType.Asociados,
                PublicSlug = "vote",
            });

        saved.Should().NotBeNull();
        saved!.PublicSlug.Should().Be("vote");
    }

    [HumansFact]
    public async Task OpenAsync_ClosedAsociadoVote_ReturnsRefusal()
    {
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        survey.IsAsociadoVote = true;
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().OpenAsync(
            survey.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("A closed Asociado vote cannot be reopened.");
        await _repo.DidNotReceive().SetStatusAsync(
            Arg.Any<Guid>(), Arg.Any<SurveyStatus>(), Arg.Any<Instant?>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateAsync_OpenedAsociadoVote_ReturnsRefusal()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.IsAsociadoVote = true;
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var act = async () => await CreateService().UpdateAsync(
            survey.Id,
            Input() with { IsAsociadoVote = false });

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_VoteReadOnly");
        result.Error.DiagnosticMessage.Should().Match("*cannot be edited after it has opened*");
        await _repo.DidNotReceive().UpdateAsync(
            Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AsociadoVote_Open_EmbargoesAnswerResults()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.IsAsociadoVote = true;
        var questionId = Guid.NewGuid();
        survey.Questions = [TextQuestion(questionId, survey.Id, 1)];
        var response = SubmittedResponse(
            survey.Id,
            ResponseAnonymity.Identified,
            SurveyInputMethod.UserSpecificLink,
            _clock.GetCurrentInstant(),
            Guid.NewGuid(),
            TextAnswer(questionId, "secret"));
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([response]);
        _repo.GetInvitationsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns([.. Enumerable.Range(0, 4).Select(index => new SurveyInvitation
            {
                Id = Guid.NewGuid(),
                SurveyId = survey.Id,
                UserId = Guid.NewGuid(),
                SentAt = _clock.GetCurrentInstant(),
                Started = index < 2,
            })]);

        var service = CreateResults();
        var scoped = await service.GetScopedResultsAsync(
            survey.Id, SurveyResultsScope.Combined);
        var publicResults = await service.GetResultsAsync(survey.Id);
        var export = await service.GetResponseExportAsync(survey.Id);

        scoped!.IsEmbargoed.Should().BeTrue();
        scoped.Results.ResponseCount.Should().Be(1);
        scoped.Results.InvitedCount.Should().Be(4);
        scoped.Results.Questions.Should().BeEmpty();
        scoped.Results.IdentifiedRespondents.Should().BeEmpty();
        scoped.UnattributedBallots.Should().BeEmpty();
        scoped.RankedQuestions.Should().BeEmpty();
        publicResults.Should().BeNull();
        export.Should().BeNull();
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AsociadoVote_Closed_ExportsWithoutIdentity()
    {
        var survey = SurveyWith(SurveyStatus.Closed, SurveyAudienceType.Asociados, null);
        survey.IsAsociadoVote = true;
        var questionId = Guid.NewGuid();
        survey.Questions = [TextQuestion(questionId, survey.Id, 1)];
        var now = _clock.GetCurrentInstant();
        var responses = new[]
        {
            SubmittedResponse(
                survey.Id,
                ResponseAnonymity.CompletionTracked,
                SurveyInputMethod.UserSpecificLink,
                now,
                null,
                TextAnswer(questionId, "unlinkable")),
            SubmittedResponse(
                survey.Id,
                ResponseAnonymity.Identified,
                SurveyInputMethod.UserSpecificLink,
                now,
                Guid.NewGuid(),
                TextAnswer(questionId, "legacy")),
        };
        Array.Sort(responses, (a, b) => a.Id.CompareTo(b.Id));
        responses[0].SubmittedAt = now;
        responses[1].SubmittedAt = now - Duration.FromDays(1);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(responses);

        var scoped = await CreateResults().GetScopedResultsAsync(
            survey.Id, SurveyResultsScope.Combined);
        var export = await CreateResults().GetResponseExportAsync(survey.Id);

        scoped!.IsAsociadoVote.Should().BeTrue();
        scoped.Results.IdentifiedRespondents.Should().BeEmpty();
        scoped.UnattributedBallots.Should().HaveCount(2);
        scoped.UnattributedBallots!
            .SelectMany(ballot => ballot.Answers)
            .Select(answer => answer.TextValue)
            .Should().BeEquivalentTo("unlinkable", "legacy");
        export!.Rows.Should().HaveCount(2).And.OnlyContain(row =>
            row.UserId == null && row.UserName == null && row.SubmittedAt == null);
        export.Rows.Select(row => row.ResponseId).Should().Equal(responses[0].Id, responses[1].Id);
        await _userService.DidNotReceive().GetUserInfosAsync(
            Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task UpdateAsync_RankedAfterFirstAnswer_IsFrozen()
    {
        // Not an Asociado vote: the freeze must hold on its own, without the open-vote lock.
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        var questionId = Guid.NewGuid();
        survey.Questions = [RankedQuestion(questionId, survey.Id)];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.HasSavedAnswersAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(true);
        var changed = RankedInput(
            questionId,
            allowEqualRanks: false,
            options: [Opt("b", "B", 1), Opt("a", "A", 2), Opt("c", "C", 3)]);

        var act = async () => await CreateService().UpdateAsync(
            survey.Id, Input(changed));

        var result = await act();
        result.Succeeded.Should().BeFalse();
        result.SurveyId.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Key.Should().Be("Surveys_Validation_FrozenRankedSettings");
        result.Error.DiagnosticMessage.Should().Match("*cannot change after the first saved answer*");
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SetRankedAvailabilityAsync_BeforeClose_ReturnsRefusal()
    {
        var survey = SurveyWith(SurveyStatus.Closed, SurveyAudienceType.Asociados, null);
        survey.IsAsociadoVote = true;
        var questionId = Guid.NewGuid();
        var question = RankedQuestion(questionId, survey.Id);
        question.RankedUnavailableOptionValues = ["b"];
        survey.Questions = [question];
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        Survey? captured = null;
        _repo.When(repo => repo.UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>()))
            .Do(call => captured = call.Arg<Survey>());
        var actor = Guid.NewGuid();

        ActAs(actor);
        var result = await CreateService().SetRankedAvailabilityAsync(
            survey.Id, questionId, ["c", "unknown"]);

        result.Succeeded.Should().BeTrue();
        result.SurveyId.Should().Be(survey.Id);
        captured!.Questions.Single().RankedUnavailableOptionValues.Should().Equal("c");
        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyUpdated,
            SurveysAuditSubjectTypes.Survey,
            survey.Id,
            Arg.Is<string>(value => value.Contains("unavailable (c)", StringComparison.Ordinal)
                && value.Contains("restored (b)", StringComparison.Ordinal)),
            actor);
    }

    [HumansTheory]
    [InlineData("open", "Candidate availability can only change after the vote closes.")]
    [InlineData("missing-survey", "Survey not found.")]
    [InlineData("missing-question", "Ranked-choice question not found.")]
    [InlineData("wrong-question-type", "Ranked-choice question not found.")]
    public async Task SetRankedAvailabilityAsync_InvalidTarget_ReturnsRefusal(string target, string reason)
    {
        var survey = SurveyWith(string.Equals(target, "open", StringComparison.Ordinal) ? SurveyStatus.Open : SurveyStatus.Closed, SurveyAudienceType.Asociados, null);
        survey.IsAsociadoVote = true;
        var questionId = Guid.NewGuid();
        var question = RankedQuestion(questionId, survey.Id);
        if (string.Equals(target, "wrong-question-type", StringComparison.Ordinal)) question.Type = SurveyQuestionType.ShortText;
        survey.Questions = [question];
        if (!string.Equals(target, "missing-survey", StringComparison.Ordinal))
            _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().SetRankedAvailabilityAsync(
            survey.Id, string.Equals(target, "missing-question", StringComparison.Ordinal) ? Guid.NewGuid() : questionId,
            ["b"]);

        result.Succeeded.Should().BeFalse();
        result.Error!.DiagnosticMessage.Should().Be(reason);
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<Survey>(), Arg.Any<CancellationToken>());
        await _audit.DidNotReceive().LogAsync(
            Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task RankedResults_Closed_RecountAvailableOptions()
    {
        var survey = SurveyWith(SurveyStatus.Closed, null, null);
        survey.IsAsociadoVote = true;
        var questionId = Guid.NewGuid();
        var question = RankedQuestion(questionId, survey.Id);
        question.RankedUnavailableOptionValues = ["b"];
        survey.Questions = [question];
        var responses = new[]
        {
            SubmittedResponse(
                survey.Id, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
                _clock.GetCurrentInstant(), Guid.NewGuid(),
                RankedAnswerFor(questionId, [["a"], ["b"]], "c")),
            SubmittedResponse(
                survey.Id, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
                _clock.GetCurrentInstant(), Guid.NewGuid(),
                RankedAnswerFor(questionId, [["a"], ["b"], ["c"]])),
            SubmittedResponse(
                survey.Id, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
                _clock.GetCurrentInstant(), Guid.NewGuid(),
                RankedAnswerFor(questionId, [["b"], ["c"], ["a"]])),
            SubmittedResponse(
                survey.Id, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
                _clock.GetCurrentInstant(), Guid.NewGuid(),
                RankedAnswerFor(questionId, [["b"], ["c"], ["a"]])),
            SubmittedResponse(
                survey.Id, ResponseAnonymity.Identified, SurveyInputMethod.UserSpecificLink,
                _clock.GetCurrentInstant(), Guid.NewGuid(),
                RankedAnswerFor(questionId, [["c"], ["a"], ["b"]])),
        };
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.GetResponsesForResultsAsync(survey.Id, Arg.Any<CancellationToken>())
            .Returns(responses);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>());

        var scoped = await CreateResults().GetScopedResultsAsync(
            survey.Id, SurveyResultsScope.Combined);

        var ranked = scoped!.RankedQuestions![questionId];
        ranked.OriginalOfficialResult.WinnerValue.Should().Be("a");
        ranked.CurrentOfficialResult.WinnerValue.Should().Be("c");
        ranked.OriginalPreferenceCycle.Should().HaveCount(4);
        ranked.OriginalPreferenceCycle[0].Should().Be(ranked.OriginalPreferenceCycle[^1]);
        ranked.CurrentPreferenceCycle.Should().BeEmpty();
        ranked.Methods.Select(method => method.MethodKey).Should().Equal(
            "Surveys_Results_MethodRankedPairsOfficial", "Surveys_Results_MethodCondorcetCheck", "Surveys_Results_MethodBordaCount");
        ranked.Candidates.Single(candidate => string.Equals(candidate.Value, "c", StringComparison.Ordinal))
            .RejectionCount.Should().Be(1);
        ranked.Candidates.Single(candidate => string.Equals(candidate.Value, "b", StringComparison.Ordinal))
            .IsAvailable.Should().BeFalse();
    }

    [HumansFact]
    public async Task SubmitForApprovalAsync_OwnDraft_BecomesPending()
    {
        var authorId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Draft, null, null, createdByUserId: authorId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        ActAs(authorId);
        var result = await CreateService().SubmitForApprovalAsync(survey.Id);
        result.Succeeded.Should().BeTrue();

        await _repo.Received(1).SubmitForApprovalAsync(survey.Id, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveySubmittedForApproval, "Survey", survey.Id, Arg.Any<string>(), authorId);
    }

    [HumansFact]
    public async Task SubmitForApprovalAsync_NonAuthor_ReturnsRefusal()
    {
        var authorId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.Draft, null, null, createdByUserId: authorId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().SubmitForApprovalAsync(
            survey.Id);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Surveys_SubmitNotAuthor");
        _audit.ReceivedCalls().Should().BeEmpty();
        await _repo.DidNotReceive().SubmitForApprovalAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(SurveyStatus.PendingApproval)]
    [InlineData(SurveyStatus.Open)]
    [InlineData(SurveyStatus.Closed)]
    public async Task SubmitForApprovalAsync_NotDraft_ReturnsRefusal(SurveyStatus status)
    {
        var authorId = Guid.NewGuid();
        var survey = SurveyWith(status, null, null, createdByUserId: authorId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        ActAs(authorId);
        var result = await CreateService().SubmitForApprovalAsync(
            survey.Id);

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Surveys_SubmitNotDraft");
        _audit.ReceivedCalls().Should().BeEmpty();
        await _repo.DidNotReceive().SubmitForApprovalAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SubmitForApprovalAsync_SurveyMissing_ReturnsRefusal()
    {
        _repo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Survey?)null);

        var result = await CreateService().SubmitForApprovalAsync(
            Guid.NewGuid());

        result.Succeeded.Should().BeFalse();
        result.ErrorKey.Should().Be("Surveys_PreviewNotFound");
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task ApproveAndSendAsync_Valid_OpensThenSends()
    {
        var authorId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.PendingApproval, SurveyAudienceType.Team, teamId, createdByUserId: authorId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _repo.When(x => x.ApproveAsync(survey.Id, Arg.Any<Instant>(), Arg.Any<CancellationToken>()))
            .Do(_ => survey.Status = SurveyStatus.Open); // mirrors the real repo persisting before the send re-reads
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns(TeamWith(teamId, recipient));

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(new Dictionary<Guid, UserInfo> { [recipient] = UserInfoWithName(recipient, string.Empty, string.Empty).WithEmail("recipient@example.org") }));

        var boardUserId = Guid.NewGuid();
        ActAs(boardUserId);
        var result = await CreateService().ApproveAsync(
            survey.Id);

        result.Succeeded.Should().BeTrue();
        result.Send!.InvitationsProcessed.Should().Be(1);
        result.Send!.EmailsQueued.Should().Be(1);
        await _repo.Received(1).ApproveAsync(survey.Id, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>());
        await _repo.Received(1).AddInvitationAsync(
            Arg.Is<SurveyInvitation>(i => i.UserId == recipient), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyApproved, "Survey", survey.Id, Arg.Any<string>(), boardUserId, authorId, AuditSubjectTypes.User);
        await _audit.Received(1).LogAsync(SurveysAuditActions.SurveyInvitesSent, "Survey", survey.Id, Arg.Any<string>(), boardUserId);
    }

    [HumansFact]
    public async Task ApproveAndSendAsync_NonManager_IsDenied()
    {
        var survey = SurveyWith(SurveyStatus.PendingApproval, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        ActAs(Guid.NewGuid(), manages: false, sees: true);
        var act = () => CreateService().ApproveAsync(survey.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceive().ApproveAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(SurveyStatus.Draft)]
    [InlineData(SurveyStatus.Open)]
    [InlineData(SurveyStatus.Closed)]
    public async Task ApproveAndSendAsync_NotPending_ReturnsRefusal(SurveyStatus status)
    {
        var survey = SurveyWith(status, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().ApproveAsync(
            survey.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("Only a survey pending approval can be approved.");
        await _repo.DidNotReceive().ApproveAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ApproveAndSendAsync_NoAudience_StaysPending()
    {
        // Open is not a state the author can edit out of, so a misconfigured audience has to
        // fail before approval is persisted — otherwise the survey is stranded Open and out
        // of the Board's queue.
        var survey = SurveyWith(SurveyStatus.PendingApproval, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().ApproveAsync(
            survey.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("Survey has no audience to invite.");
        await _repo.DidNotReceive().ApproveAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        survey.Status.Should().Be(SurveyStatus.PendingApproval);
    }

    [HumansFact]
    public async Task ApproveAndSendAsync_EmptyAudience_StaysPending()
    {
        // Well-formed configuration — a Team audience carrying a team id — but the team is gone,
        // so there is nobody to ask. Approving would open a survey that invites no one and put it
        // out of the Board's reach, so this fails in the queue like a missing audience does.
        var teamId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.PendingApproval, SurveyAudienceType.Team, teamId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _teamService.GetTeamAsync(teamId, Arg.Any<CancellationToken>()).Returns((TeamInfo?)null);

        var result = await CreateService().ApproveAsync(
            survey.Id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("This survey's audience resolves to nobody to invite.");
        await _repo.DidNotReceive().ApproveAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        survey.Status.Should().Be(SurveyStatus.PendingApproval);
    }

    [HumansFact]
    public async Task RejectAsync_Pending_ReturnsToDraft()
    {
        var authorId = Guid.NewGuid();
        var survey = SurveyWith(SurveyStatus.PendingApproval, null, null, createdByUserId: authorId);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var boardUserId = Guid.NewGuid();
        ActAs(boardUserId);
        var result = await CreateService().RejectAsync(
            survey.Id, "  Please clarify Q3.  ");

        result.Succeeded.Should().BeTrue();
        await _repo.Received(1).RejectAsync(survey.Id, "Please clarify Q3.", _clock.GetCurrentInstant(), Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(
            SurveysAuditActions.SurveyRejected, "Survey", survey.Id, Arg.Any<string>(), boardUserId, authorId, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task RejectAsync_OversizedNote_ReturnsRefusal()
    {
        var survey = SurveyWith(SurveyStatus.PendingApproval, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().RejectAsync(
            survey.Id, new string('x', 4001));

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("A rejection note must be 4000 characters or fewer.");
        await _repo.DidNotReceive().RejectAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RejectAsync_NoteAtLimit_IsAccepted()
    {
        var survey = SurveyWith(SurveyStatus.PendingApproval, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        var note = new string('x', 4000);

        var result = await CreateService().RejectAsync(
            survey.Id, "  " + note + "  ");

        result.Succeeded.Should().BeTrue();
        await _repo.Received(1).RejectAsync(survey.Id, note, _clock.GetCurrentInstant(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ManagerWrites_NonManager_AreDenied()
    {
        var survey = StoredSurvey(SurveyStatus.Closed);
        ActAs(Guid.NewGuid(), manages: false, sees: true);
        var service = CreateService();

        await FluentActions.Awaiting(() => service.OpenAsync(survey.Id)).Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => service.CloseAsync(survey.Id)).Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => service.SetRankedAvailabilityAsync(survey.Id, Guid.NewGuid(), []))
            .Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => CreateInvitations().SendInvitesAsync(survey.Id))
            .Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceiveWithAnyArgs().SetStatusAsync(default, default, default, default, default);
    }

    [HumansFact]
    public async Task GetResponseExportAsync_Board_IsDenied()
    {
        var survey = StoredSurvey(SurveyStatus.Closed);
        ActAs(Guid.NewGuid(), manages: false, sees: true);

        var act = () => CreateResults().GetResponseExportAsync(survey.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task UpdateAsync_RunnerOutsideDraft_IsRefused()
    {
        var author = Guid.NewGuid();
        var survey = StoredSurvey(SurveyStatus.PendingApproval, makerId: author);
        ActAs(author, manages: false, sees: false);

        var result = await CreateService().UpdateAsync(survey.Id, Input());

        result.Error!.Key.Should().Be("Surveys_Validation_SaveNotAuthor");
        await _repo.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [HumansFact]
    public async Task RejectAsync_NonManager_IsDenied()
    {
        var survey = SurveyWith(SurveyStatus.PendingApproval, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        ActAs(Guid.NewGuid(), manages: false, sees: true);
        var act = () => CreateService().RejectAsync(survey.Id, "note");

        await act.Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceive().RejectAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task RejectAsync_BlankNote_ReturnsRefusal(string? note)
    {
        var survey = SurveyWith(SurveyStatus.PendingApproval, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().RejectAsync(
            survey.Id, note!);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("A rejection note is required.");
        await _repo.DidNotReceive().RejectAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(SurveyStatus.Draft)]
    [InlineData(SurveyStatus.Open)]
    [InlineData(SurveyStatus.Closed)]
    public async Task RejectAsync_NotPending_ReturnsRefusal(SurveyStatus status)
    {
        var survey = SurveyWith(status, null, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);

        var result = await CreateService().RejectAsync(
            survey.Id, "note");

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("Only a survey pending approval can be rejected.");
        await _repo.DidNotReceive().RejectAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task OpenAsync_PendingApproval_ReturnsRefusal()
    {
        var id = StoredSurvey(SurveyStatus.PendingApproval).Id;

        var result = await CreateService().OpenAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("A survey pending approval must be approved or rejected, not opened directly.");
        await _repo.DidNotReceive().SetStatusAsync(Arg.Any<Guid>(), Arg.Any<SurveyStatus>(), Arg.Any<Instant?>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CloseAsync_PendingApproval_ReturnsRefusal()
    {
        // Closed reopens through OpenAsync, so closing a pending submission would walk it out of
        // the approval gate: PendingApproval → Closed → Open, no approval recorded, nobody invited.
        var id = StoredSurvey(SurveyStatus.PendingApproval).Id;

        var result = await CreateService().CloseAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Refusal.Should().Be("A survey pending approval must be approved or rejected, not closed.");
        await _repo.DidNotReceive().SetStatusAsync(Arg.Any<Guid>(), Arg.Any<SurveyStatus>(), Arg.Any<Instant?>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetAdminSummariesAsync_Author_SeesOwnSurveys()
    {
        var authorId = Guid.NewGuid();
        var mine = SurveyWith(SurveyStatus.Draft, null, null, createdByUserId: authorId);
        var someoneElses = SurveyWith(SurveyStatus.Open, null, null, createdByUserId: Guid.NewGuid());
        _repo.GetAllSummariesAsync(Arg.Any<CancellationToken>()).Returns(new List<Survey> { mine, someoneElses });
        _repo.GetInvitedCountsBySurveyAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, int>());
        _repo.GetResponseCountsBySurveyAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, int>());

        ActAs(authorId, manages: false, sees: false);
        var result = await CreateService().GetAdminSummariesAsync();

        result.Should().ContainSingle(s => s.Id == mine.Id);
        result.Should().NotContain(s => s.Id == someoneElses.Id);
    }

    [HumansFact]
    public async Task GetAdminSummariesAsync_BoardOrAdmin_SeesEverySurvey()
    {
        var mine = SurveyWith(SurveyStatus.Draft, null, null, createdByUserId: Guid.NewGuid());
        var someoneElses = SurveyWith(SurveyStatus.Open, null, null, createdByUserId: Guid.NewGuid());
        _repo.GetAllSummariesAsync(Arg.Any<CancellationToken>()).Returns(new List<Survey> { mine, someoneElses });
        _repo.GetInvitedCountsBySurveyAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, int>());
        _repo.GetResponseCountsBySurveyAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, int>());

        var result = await CreateService().GetAdminSummariesAsync();

        result.Should().Contain(s => s.Id == mine.Id);
        result.Should().Contain(s => s.Id == someoneElses.Id);
    }

    [HumansFact]
    public async Task GetAdminSummariesAsync_PublicSurvey_CarriesLinkSettings()
    {
        var survey = SurveyWith(SurveyStatus.Open, null, null);
        survey.AllowAnonymous = true;
        survey.PublicSlug = "budget";
        _repo.GetAllSummariesAsync(Arg.Any<CancellationToken>()).Returns(new List<Survey> { survey });
        _repo.GetInvitedCountsBySurveyAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, int>());
        _repo.GetResponseCountsBySurveyAsync(Arg.Any<CancellationToken>()).Returns(new Dictionary<Guid, int>());

        var result = await CreateService().GetAdminSummariesAsync();

        result.Should().ContainSingle(s => s.AllowAnonymous && s.PublicSlug == "budget");
    }

    [HumansFact]
    public async Task GetPendingApprovalQueueAsync_MixedStatuses_ReturnsPendingOnly()
    {
        var authorA = Guid.NewGuid();
        var authorB = Guid.NewGuid();
        var older = SurveyWith(SurveyStatus.PendingApproval, null, null, createdByUserId: authorA);
        older.SubmittedAt = _clock.GetCurrentInstant() - Duration.FromDays(2);
        var newer = SurveyWith(SurveyStatus.PendingApproval, null, null, createdByUserId: authorB);
        newer.SubmittedAt = _clock.GetCurrentInstant() - Duration.FromDays(1);
        var draft = SurveyWith(SurveyStatus.Draft, null, null);
        _repo.GetAllSummariesAsync(Arg.Any<CancellationToken>()).Returns(new List<Survey> { newer, older, draft });
        var result = await CreateService().GetPendingApprovalQueueAsync();

        result.Select(r => r.Id).Should().BeEquivalentTo([older.Id, newer.Id]);
        result.Should().NotContain(r => r.Id == draft.Id);
        result.Single(r => r.Id == older.Id).CreatedByUserId.Should().Be(authorA);
        result.Single(r => r.Id == older.Id).SubmittedAt.Should().Be(older.SubmittedAt);
        result.Single(r => r.Id == newer.Id).SubmittedAt.Should().Be(newer.SubmittedAt);
    }

    [HumansFact]
    public async Task IsEligibleAsociadoAsync_NoConsentReview_IsEligible()
    {
        var userId = Guid.NewGuid();
        var asociado = Asociado(userId);
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(asociado);
        _userService.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(new List<UserInfo> { asociado });
        var survey = SurveyWith(SurveyStatus.Draft, SurveyAudienceType.Asociados, null);
        _repo.GetByIdAsync(survey.Id, Arg.Any<CancellationToken>()).Returns(survey);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>
            { [userId] = asociado.WithEmail("voter@example.org") });
        var invitations = CreateInvitations();

        (await CreateAudience().IsEligibleAsociadoAsync(userId))
            .Should().BeTrue();
        (await invitations.PreviewAudienceCountAsync(survey.Id))
            .Should().Be(1);
    }

    [HumansFact]
    public async Task IsEligibleAsociadoAsync_IdResolvesElsewhere_IsRejected()
    {
        // Every caller passes an id a draft, invitation or response is stored under. An
        // archived id resolves to an eligible survivor, but answering under it would give one
        // Asociado two ballots.
        var archived = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _userService.GetUserInfoAsync(archived, Arg.Any<CancellationToken>())
            .Returns(Asociado(survivor));
        _userService.GetUserInfoAsync(survivor, Arg.Any<CancellationToken>())
            .Returns(Asociado(survivor));

        (await CreateAudience().IsEligibleAsociadoAsync(archived))
            .Should().BeFalse();
        (await CreateAudience().IsEligibleAsociadoAsync(survivor))
            .Should().BeTrue();
    }
}
