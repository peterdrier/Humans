using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Xunit;
using Humans.Base.Constants;
using Humans.Base.Extensions;
using AwesomeAssertions;
using System.Security.Claims;
using Humans.Expenses.Controllers;
using Humans.Expenses.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using System.Globalization;
using Humans.Expenses.Contracts;
using Humans.Expenses.Domain;
using Humans.Base.Interfaces;
using Humans.Budget.Contracts;
using Humans.Finance.Contracts;
using Humans.Holded.Contracts;
using Humans.Preapprovals.Contracts;
using Humans.Expenses.Data;
using Humans.Teams.Contracts;
using Humans.Expenses.Services;
using Humans.Expenses.Services.Dtos;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Localization;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Email.Contracts;
using Humans.Expenses.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Humans.Users.Contracts;

namespace Humans.Expenses.Tests.Services;

// The drain gate is static (one drain per process), so classes that drain run serially.
[Collection("HoldedDrainGate")]
public sealed class ExpenseReportServiceTests
{
    [HumansFact]
    public async Task GetMeters_RevokedHolder_MatchesCorrectionPrompt()
    {
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Revoked) with
        { CorrectionPrompt = (reportId, "PreapprovalGrantDecided", "correction-key") };
        await SeedGrantReportAsync(reportId, submitter, grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant);
        _sut.As(Caller, submitter);
        var meter = (await _sut.GetMetersAsync(submitter)).Should().ContainSingle().Subject;
        meter.ActionUrl.Should().Be($"/Expenses/{reportId}");
        meter.PromptKeys.Should().ContainSingle().Which.Should().Be(("PreapprovalGrantDecided", "correction-key"));
        (await _sut.GetMetersAsync(Guid.NewGuid())).Should().BeEmpty();
        await _sut.WithdrawAsync(reportId);
        (await _sut.GetMetersAsync(submitter)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_RevokedOtherReport_GetsNoCorrection()
    {
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Revoked) with
        { CorrectionPrompt = (Guid.NewGuid(), "PreapprovalGrantDecided", "another-report") };
        await SeedGrantReportAsync(reportId, submitter, grant.Id, ExpenseReportStatus.Draft);
        PutGrant(grant);
        _sut.As(Caller, submitter);
        (await _sut.GetMetersAsync(submitter)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateDraft_RevokedHolder_CompletesPromptAfterCommit()
    {
        var completed = TrackPreapprovalCompletions();
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Revoked) with
        { CorrectionPrompt = (reportId, "PreapprovalGrantDecided", "correction-key") };
        await SeedGrantReportAsync(reportId, submitter, grant.Id, ExpenseReportStatus.Draft);
        PutGrant(grant);
        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(reportId, CategoryAccountNumber, null, null);
        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        completed.Should().Equal(true);
        (await _sut.GetAsync(reportId))!.PreapprovalGrantId.Should().BeNull();
        await _preapprovalWrites.Received(1).ReleaseAsync(grant.Id, reportId, submitter,
            Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    private readonly IStringLocalizer<ExpensesResource> _localizer =
        new StringLocalizer<ExpensesResource>(new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance));

    private static readonly Instant FakeNow = Instant.FromUtc(2026, 5, 10, 12, 0);

    private readonly IAuditLogService _auditLog = Substitute.For<IAuditLogService>();
    private readonly FakeClock _clock = new(FakeNow);

    private readonly IExpenseRepository _expenseRepo;
    private readonly IFileStorage _fileStorage;
    private readonly IBudgetService _budgetService;
    private readonly IPermissionLookup _permissions = Substitute.For<IPermissionLookup>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly IUserService _userService;
    private readonly IFinanceService _finance = Substitute.For<IFinanceService>();
    private readonly IFinanceWrite _financeWrite = Substitute.For<IFinanceWrite>();
    private readonly IEmailService _emailService = Substitute.For<IEmailService>();
    private readonly IHoldedService _holdedService = Substitute.For<IHoldedService>();
    private readonly IHoldedWrite _holdedWrite = Substitute.For<IHoldedWrite>();
    private readonly IPreapprovalService _preapprovals = Substitute.For<IPreapprovalService>();
    private readonly Dictionary<Guid, GrantOption> _grantStore = new();
    private readonly IPreapprovalWrite _preapprovalWrites = Substitute.For<IPreapprovalWrite>();
    private Guid AsFinance(Guid userId)
    {
        _roles.HasActiveRoleAsync(userId, FinanceRoles.FinanceAdmin, Arg.Any<CancellationToken>()).Returns(true);
        return userId;
    }

    private readonly ExpenseReportService _sut;
    private readonly ExpenseReviewService _review;
    private FakeCurrentUserContext Caller { get; } = new();
    /// <summary>The caller's roles for the service's caller check: Admin, unless a test says otherwise. The service's
    /// own role reads (finance correction windows) stay on <see cref="_roles"/>.</summary>
    private readonly ISystemRoleService _callerRoles = Substitute.For<ISystemRoleService>();
    private readonly ExpenseCaller _expenseCaller;

    /// <summary>The Holded account Finance maps the active year's test category to.</summary>
    private const int CategoryAccountNumber = 62900101;
    private const string CategoryAccountId = "acc-cat";
    /// <summary>A managed account with no budget-category mapping: books straight to Finance.</summary>
    private const int OtherAccountNumber = 62900900;
    private const string OtherAccountId = "acc-other";
    private readonly ExpenseReportBackgroundProcessor _backgroundProcessor;

    private readonly DbContextOptions<ExpensesDbContext> _expensesOptions =
        TestDbOptions.InMemory<ExpensesDbContext>();

    public ExpenseReportServiceTests()
    {
        _preapprovals.GetGrantsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => _grantStore.Values.ToList());
        _preapprovalWrites.ReleaseAsync(default, default, default, default, Arg.Any<Action<Func<CancellationToken, Task>>>()).ReturnsForAnyArgs(new PreapprovalWriteResult());
        _preapprovalWrites.ConsumeAsync(default, default, default, default, Arg.Any<Action<Func<CancellationToken, Task>>>()).ReturnsForAnyArgs(new PreapprovalWriteResult());
        _expenseRepo = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(_expensesOptions));

        // DrainHoldedOutboxAsync returns early unless IHoldedService.IsConfigured, so the
        // substitute has to claim a key or it returns before touching anything.
        _holdedService.IsConfigured.Returns(true);

        _fileStorage = Substitute.For<IFileStorage>();
        _budgetService = Substitute.For<IBudgetService>();
        _userService = Substitute.For<IUserService>();
        _userService.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], null));

        _expenseCaller = NewExpenseCaller();
        _sut = new ExpenseReportService(_expenseRepo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        _review = new ExpenseReviewService(_expenseRepo, _sut, _expenseCaller, _budgetService, PermissionService(), _userService, _roles, _emailService, TestExpensesEmails.Create(), _auditLog, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReviewService>.Instance);
        _backgroundProcessor = new ExpenseReportBackgroundProcessor(
            _expenseRepo, _fileStorage, _userService, _holdedService, _holdedWrite, _finance, _financeWrite, _auditLog, _clock,
            NullLogger<ExpenseReportBackgroundProcessor>.Instance);
    }

    /// <summary>The caller's permission answers come from <see cref="_permissions"/>, asked for the signed-in caller.</summary>
    private IPermissionService PermissionService()
    {
        var service = Substitute.For<IPermissionService>();
        service.HasAsync(Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(call => Caller.UserId is { } id
                ? _permissions.HoldsAsync(id, call.ArgAt<string>(0), call.ArgAt<Owner>(1), call.ArgAt<CancellationToken>(2))
                : Task.FromResult(false));
        return service;
    }

    private ExpenseCaller NewExpenseCaller()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserInfo.Create(new User { Id = call.Arg<Guid>() }, [], [], null));
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        return new ExpenseCaller(Caller, users, _callerRoles, _budgetService, PermissionService(), _preapprovals);
    }

    private static UserInfo WrapInUserInfo(Guid userId, ProfileInfo profile, string burnerName = "", string firstName = "", string lastName = "") => UserInfo.Create(
        user: new User
        {
            Id = userId,
            BurnerName = burnerName,
            FirstName = firstName,
            LastName = lastName,
            PreferredLanguage = "en",
            CreatedAt = FakeNow,
        },
        userEmails: [],
        externalLogins: [],
        profile: profile);

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attachment_Pdf_PreservesBytesWithDisposition(bool inline)
    {
        SetupActiveYear();
        var actorId = Guid.NewGuid();
        var id = (await _sut.As(Caller, actorId).CreateDraftAsync(actorId, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, actorId).AddLineAsync(id, "Item", 10m)).LineId!.Value;
        await using var stream = new MemoryStream([1, 2, 3]);
        var attachmentIdOutcome = await _sut.As(Caller, actorId).AttachFileToLineAsync(
            id, lineId, "receipt.pdf", "application/pdf", stream);
        attachmentIdOutcome.Succeeded.Should().BeTrue();
        var attachmentId = (await _sut.GetAsync(id))!.Lines.Single(l => l.Id == lineId).AttachmentId!.Value;
        _userService.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actorId }, [], [], null));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(),
            Arg.Any<IEnumerable<IAuthorizationRequirement>>()).Returns(AuthorizationResult.Success());
        _fileStorage.TryReadAsync(ExpenseReportService.AttachmentKey(attachmentId, ".pdf"), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<byte[]?>([4, 5, 6]));
        var controller = new ExpensesController(Substitute.For<IPermissionService>(), _userService, _sut, _review, _budgetService, _finance, _preapprovals,
            authorization, _clock, FixedOrgTimeZone.Madrid, NullLogger<ExpensesController>.Instance, _localizer)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
                }
            },
        };
        Task<IActionResult> ReadAttachmentAsync() => inline ? controller.AttachmentView(attachmentId) : controller.Attachment(attachmentId);

        var file = (await ReadAttachmentAsync()).Should().BeOfType<FileContentResult>().Subject;
        file.FileContents.Should().Equal(4, 5, 6);
        file.ContentType.Should().Be("application/pdf");
        file.FileDownloadName.Should().Be(inline ? "" : "receipt.pdf");
    }

    [HumansFact]
    public async Task Review_Submitters_PassedAsIdsOnly()
    {
        var (year, category) = SetupActiveYear();
        var viewerId = Guid.NewGuid();
        var namedId = Guid.NewGuid();
        var blankId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        foreach (var userId in new[] { namedId, blankId, missingId })
            await SeedReportWithStatusAsync(Guid.NewGuid(), userId, category.Id, year.Id, ExpenseReportStatus.Submitted);
        _userService.GetUserInfoAsync(viewerId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = viewerId }, [], [], null));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(AuthorizationResult.Success());
        var controller = new ExpensesController(Substitute.For<IPermissionService>(), _userService, _sut.As(Caller, viewerId), _review, _budgetService, _finance, _preapprovals,
            authorization, _clock, FixedOrgTimeZone.Madrid, NullLogger<ExpensesController>.Instance, _localizer)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, viewerId.ToString())], "test")),
                }
            },
        };
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());

        var model = (await controller.Review()).Should().BeOfType<ViewResult>().Subject.Model
            .Should().BeOfType<ExpenseReviewViewModel>().Subject;
        model.Reports.Should().HaveCount(3);
        model.Reports.Select(r => r.SubmitterUserId).Should().BeEquivalentTo([namedId, blankId, missingId]);
        await _userService.DidNotReceiveWithAnyArgs().GetUserInfosAsync(default!);
        controller.TempData.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("audit")]
    [InlineData("unverifiable")]
    public async Task CreateDraftAsync_Failure_ReportsOnlyConfirmedSavedDrafts(string failureStage)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var failure = new IOException("Draft creation dependency failed");
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions);
        if (!string.Equals(failureStage, "audit", StringComparison.Ordinal))
            options.AddInterceptors(new FailRemovalSave(failure, string.Equals(failureStage, "before", StringComparison.Ordinal)));
        var inner = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(options.Options));
        Guid? attemptedId = null;
        var repository = Substitute.For<IExpenseRepository>();
        repository.AddDraftAsync(Arg.Any<ExpenseReport>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            attemptedId = call.Arg<ExpenseReport>().Id;
            await inner.AddDraftAsync(call.Arg<ExpenseReport>(), call.Arg<CancellationToken>());
        });
        repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            return string.Equals(failureStage, "unverifiable", StringComparison.Ordinal)
                ? Task.FromException<ExpenseReportDto?>(new IOException("Verification unavailable"))
                : inner.GetByIdAsync(call.Arg<Guid>(), call.Arg<CancellationToken>());
        });
        if (string.Equals(failureStage, "audit", StringComparison.Ordinal))
            _auditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
                Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>()).Returns(Task.FromException(failure));
        var service = new ExpenseReportService(repository, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));

        var result = await service.As(Caller, actor).CreateDraftAsync(submitter, CategoryAccountNumber, "Draft");

        result.Succeeded.Should().BeFalse();
        attemptedId.Should().NotBeNull();
        result.ReportId.Should().Be(failureStage is "after" or "audit" ? attemptedId : null);
        result.OutcomeUncertain.Should().Be(string.Equals(failureStage, "unverifiable", StringComparison.Ordinal));
        await using var verify = new ExpensesDbContext(_expensesOptions);
        (await verify.ExpenseReports.CountAsync()).Should().Be(string.Equals(failureStage, "before", StringComparison.Ordinal) ? 0 : 1);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateDraft_UnavailableSubmitter_Refuses(bool withGrant)
    {
        SetupActiveYear();
        var submitterId = Guid.NewGuid();
        _userService.GetUserInfoAsync(submitterId, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);

        var result = await _sut.As(Caller, Guid.NewGuid()).CreateDraftAsync(submitterId, CategoryAccountNumber, "Project X",
            preapprovalGrantId: withGrant ? Guid.NewGuid() : null);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_SubmitterUnavailable");
        result.ReportId.Should().BeNull();
        result.OutcomeUncertain.Should().BeFalse();
        await using var db = new ExpensesDbContext(_expensesOptions);
        (await db.ExpenseReports.CountAsync()).Should().Be(0);
        _auditLog.ReceivedCalls().Should().BeEmpty();
        _preapprovalWrites.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateDraftAsync_New_IsDraftWithZeroTotal()
    {
        var (year, category) = SetupActiveYear();
        var userId = Guid.NewGuid();

        var id = (await _sut.As(Caller, userId).CreateDraftAsync(userId, CategoryAccountNumber, "test note")).ReportId!.Value;

        var loaded = await _sut.GetAsync(id);
        loaded.Should().NotBeNull();
        loaded.Status.Should().Be(ExpenseReportStatus.Draft);
        loaded.Total.Should().Be(0m);
        loaded.SubmitterUserId.Should().Be(userId);
        loaded.BudgetCategoryId.Should().Be(category.Id);
        loaded.BudgetYearId.Should().Be(year.Id);
        loaded.Note.Should().Be("test note");
    }

    [HumansFact]
    public async Task CreateDraftAsync_Refuses_WhenNoActiveYear()
    {
        // A budget-category account needs the active year to pin the draft's category to. The
        // refusal is a result, not an exception: the form shows it instead of a generic failure.
        SetupActiveYear();
        _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns((BudgetYearDetail?)null);

        var submitter = Guid.NewGuid();
        var result = await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X");

        result.Succeeded.Should().BeFalse();
        result.ReportId.Should().BeNull();
        result.Error.Should().BeNull("an unexpected fault is logged, not shown");
        (await _sut.GetForSubmitterAsync(submitter)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateDraftAsync_Refuses_WhenAccountIsNotOffered()
    {
        SetupActiveYear();

        var submitter = Guid.NewGuid();
        var result = await _sut.As(Caller, submitter).CreateDraftAsync(submitter, 62999999, null);

        result.Succeeded.Should().BeFalse();
        result.ReportId.Should().BeNull();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_AccountNotFound");
    }

    [HumansFact]
    public async Task CreateDraftAsync_OrphanedCategoryAccount_IsRefused()
    {
        // Finance drops a map row whose category is not in the active year from the active list
        // (ListExpenseAccountsAsync(activeOnly: true)), so the member never sees it and the service
        // refuses it like any other unknown account instead of throwing from the category lookup.
        SetupActiveYear();
        _finance.ListExpenseAccountsAsync(true, Arg.Any<CancellationToken>()).Returns(
        [
            new ExpenseAccountOption(OtherAccountNumber, OtherAccountId, "Other", IsBudgetCategory: false, IsActive: true),
        ]);

        var submitter = Guid.NewGuid();
        var result = await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, null);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_AccountInactive");
    }

    [HumansFact]
    public async Task CreateDraftAsync_MappedAccount_DerivesCategory()
    {
        var (year, category) = SetupActiveYear();
        var userId = Guid.NewGuid();

        var id = (await _sut.As(Caller, userId).CreateDraftAsync(userId, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var loaded = await _sut.GetAsync(id);
        loaded!.HoldedAccountNumber.Should().Be(CategoryAccountNumber);
        loaded.HoldedAccountId.Should().Be(CategoryAccountId);
        loaded.BudgetCategoryId.Should().Be(category.Id);
        loaded.BudgetYearId.Should().Be(year.Id);
    }

    [HumansFact]
    public async Task CreateDraftAsync_UnmappedAccount_HasNoCategoryOrYear()
    {
        SetupActiveYear();
        var userId = Guid.NewGuid();

        var id = (await _sut.As(Caller, userId).CreateDraftAsync(userId, OtherAccountNumber, null)).ReportId!.Value;

        var loaded = await _sut.GetAsync(id);
        loaded!.HoldedAccountNumber.Should().Be(OtherAccountNumber);
        loaded.HoldedAccountId.Should().Be(OtherAccountId);
        loaded.BudgetCategoryId.Should().BeNull();
        loaded.BudgetYearId.Should().BeNull();
    }

    [HumansFact]
    public async Task CreateDraftAsync_OnAnUnmappedAccount_NeedsNoActiveYear()
    {
        SetupActiveYear();
        _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns((BudgetYearDetail?)null);
        var userId = Guid.NewGuid();

        var id = (await _sut.As(Caller, userId).CreateDraftAsync(userId, OtherAccountNumber, null)).ReportId!.Value;

        (await _sut.GetAsync(id))!.BudgetYearId.Should().BeNull();
    }

    [HumansFact]
    public async Task CreateDraftAsync_DoesNotAudit_OnCreate()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X");

        // No audit on mere draft creation
        await _auditLog.DidNotReceiveWithAnyArgs().LogAsync(
            null!, null!, Guid.Empty, null!, Guid.Empty);
    }



    [HumansFact]
    public async Task UpdateDraftAsync_ReturnsSuccess_WhenDraftUpdated()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, CategoryAccountNumber, "updated note");

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Note.Should().Be("updated note");
    }



    [HumansFact]
    public async Task GetAsync_ReturnsNull_ForMissingId()
    {
        var result = await _sut.GetAsync(Guid.NewGuid());
        result.Should().BeNull();
    }

    [HumansFact]
    public async Task GetForSubmitterAsync_ScopesToSubmitter()
    {
        SetupActiveYear();
        var me = Guid.NewGuid();
        var other = Guid.NewGuid();

        await _sut.As(Caller, me).CreateDraftAsync(me, CategoryAccountNumber, "Project X");
        await _sut.As(Caller, other).CreateDraftAsync(other, CategoryAccountNumber, "Project X");

        var mine = await _sut.GetForSubmitterAsync(me);
        mine.Should().HaveCount(1);
        mine[0].SubmitterUserId.Should().Be(me);
    }

    [HumansFact]
    public async Task AddLineAsync_Line_AddedTotalUpdated()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Supplies", 25.50m)).LineId!.Value;

        var loaded = await _sut.GetAsync(id);
        loaded!.Total.Should().Be(25.50m);
        loaded.Lines.Should().HaveCount(1);
        loaded.Lines[0].Id.Should().Be(lineId);
        loaded.Lines[0].Description.Should().Be("Supplies");
        loaded.Lines[0].Amount.Should().Be(25.50m);
    }



    [HumansFact]
    public async Task AddLineAsync_ReturnsSuccess_WhenLineAdded()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.As(Caller, submitter).AddLineAsync(id, "Supplies", 25.50m);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Total.Should().Be(25.50m);
    }



    [HumansFact]
    public async Task RemoveLineAsync_Line_RemovedTotalRecomputed()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineA = (await _sut.As(Caller, submitter).AddLineAsync(id, "A", 10m)).LineId!.Value;
        (await _sut.As(Caller, submitter).AddLineAsync(id, "B", 20m)).Succeeded.Should().BeTrue();

        await _sut.As(Caller, submitter).RemoveLineAsync(id, lineA);

        var loaded = await _sut.GetAsync(id);
        loaded!.Total.Should().Be(20m);
        loaded.Lines.Should().HaveCount(1);
    }

    [HumansFact]
    public async Task RemoveLineAsync_ReturnsSuccess_WhenLineRemoved()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineA = (await _sut.As(Caller, submitter).AddLineAsync(id, "A", 10m)).LineId!.Value;
        (await _sut.As(Caller, submitter).AddLineAsync(id, "B", 20m)).Succeeded.Should().BeTrue();

        var result = await _sut.As(Caller, submitter).RemoveLineAsync(id, lineA);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Total.Should().Be(20m);
    }



    [HumansFact]
    public async Task UpdateLineAsync_Amount_RecomputesTotal()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "A", 10m)).LineId!.Value;

        await _sut.As(Caller, submitter).UpdateLineAsync(id, lineId, "A updated", 15m);

        var loaded = await _sut.GetAsync(id);
        loaded!.Total.Should().Be(15m);
        loaded.Lines[0].Description.Should().Be("A updated");
    }

    [HumansFact]
    public async Task UpdateLineAsync_ReturnsSuccess_WhenLineUpdated()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "A", 10m)).LineId!.Value;

        var result = await _sut.As(Caller, submitter).UpdateLineAsync(id, lineId, "A updated", 15m);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Total.Should().Be(15m);
    }



    [HumansFact]
    public async Task UpdateLineAsync_TravelLine_KeepsAmount()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        await _sut.AddMileageLineAsync(id, "Berlin", "Barcelona", 100m);
        var line = (await _sut.GetAsync(id))!.Lines[0];
        var originalAmount = line.Amount;

        // Editing a computed travel line would bypass the receipt waiver — must be rejected.
        var result = await _sut.As(Caller, submitter).UpdateLineAsync(id, line.Id, "hand-edited", 9999m);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_TravelLinesComputedCannotEdit");
        (await _sut.GetAsync(id))!.Lines[0].Amount.Should().Be(originalAmount);
    }

    [HumansFact]
    public async Task AttachFileToLineAsync_Valid_StoresLinksAudits()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        await using var stream = new MemoryStream([1, 2, 3]);
        var attachIdOutcome = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            id, lineId, "receipt.pdf", "application/pdf", stream);
        attachIdOutcome.Succeeded.Should().BeTrue();
        var attachId = (await _sut.GetAsync(id))!.Lines.Single(l => l.Id == lineId).AttachmentId!.Value;

        attachId.Should().NotBe(Guid.Empty);
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines[0].AttachmentId.Should().Be(attachId);

        await _fileStorage.Received(1).SaveAsync(
            $"uploads/expense-attachments/{attachId}.pdf",
            Arg.Any<Stream>(),
            Arg.Any<CancellationToken>());

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseAttachmentUploaded,
            "ExpenseReport", id,
            Arg.Any<string>(),
            submitter,
            submitter,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task AttachFileToLineAsync_ReturnsSuccess_WhenAttachmentUploaded()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        await using var stream = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            id, lineId, "receipt.pdf", "application/pdf", stream);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines[0].AttachmentId.Should().NotBeNull();
    }

    [HumansFact]
    public async Task AttachFileToLineAsync_ReturnsFailure_WhenFileTypeUnsupported()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        await using var stream = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            id, lineId, "receipt.exe", "application/octet-stream", stream);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_UnsupportedFileType");
    }

    [HumansFact]
    public async Task AttachFileToLineAsync_FilenameTooLong_Fails()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;
        await using var stream = new MemoryStream([1, 2, 3]);

        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            id, lineId, new string('a', 252) + ".pdf", "application/pdf", stream);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_FilenameTooLong");
        result.Error.Arguments.Should().Equal(255);
        await _fileStorage.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("receipt.exe", "application/octet-stream", 3, "Expenses_Validation_UnsupportedFileType")]
    [InlineData("receipt.pdf", "application/pdf", 0, "Expenses_Flash_SelectFile")]
    [InlineData("receipt.pdf", "application/pdf", 21 * 1024 * 1024, "Expenses_Validation_FileTooLarge")] // AttachmentMaxBytes is 20 MB
    public async Task AttachFileToLineAsync_InputRejected_LogsWarning(
        string fileName, string contentType, int byteCount, string expectedMessage)
    {
        var logger = new CapturingLogger<ExpenseReportService>();
        var sut = new ExpenseReportService(_expenseRepo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, logger, Options.Create(new TravelReimbursementConfig()));

        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        await using var stream = new MemoryStream(new byte[byteCount]);
        var result = await sut.As(Caller, submitter).AttachFileToLineAsync(
            id, lineId, fileName, contentType, stream);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be(expectedMessage);
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
        var warning = logger.Entries.Single(e => e.Level == LogLevel.Warning);
        warning.Exception.Should().BeNull("a rejected upload is user input, not a system failure");
        warning.Message.Should().Contain(expectedMessage,
            because: "RunMutationAsync appends the rejection as the Reason property");
        warning.Message.Should().Contain(lineId.ToString(),
            because: "the caller's structured identifiers must survive into the warning");
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }

    [HumansFact]
    public async Task AddLineAsync_BadUpload_ReturnsUploadKey()
    {
        using var culture = new CultureScope("en");
        await using var content = new MemoryStream();

        var result = await _sut.As(Caller, Guid.NewGuid()).AddLineAsync(
            Guid.NewGuid(), "Receipt", 10m,
            file: new ExpenseFileUpload("receipt.pdf", "application/pdf", content));

        result.Succeeded.Should().BeFalse();
        result.LineId.Should().BeNull();
        result.Error!.ResourceKey.Should().Be("Expenses_Flash_SelectFile");

        var actorId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        _userService.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actorId }, [], [], null));
        var reports = Substitute.For<IExpenseReportManagement>();
        var review = Substitute.For<IExpenseReview>();
        reports.GetAsync(reportId, Arg.Any<CancellationToken>()).Returns(new ExpenseReportDto
        {
            Id = reportId,
            SubmitterUserId = actorId,
            HoldedAccountNumber = 0,
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = ExpenseReportStatus.Draft,
            PayeeName = "",
            PayeeIban = "",
            Total = 0,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = []
        });
        reports.As(Caller, actorId).AddLineAsync(reportId, "Receipt", 10m,
            ExpenseLineType.Receipt, null, Arg.Any<ExpenseFileUpload?>(), Arg.Any<CancellationToken>()).Returns(result);
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(),
            Arg.Any<IEnumerable<IAuthorizationRequirement>>()).Returns(AuthorizationResult.Success());
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(AuthorizationResult.Failed());
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test"))
        };
        var controller = new ExpensesController(Substitute.For<IPermissionService>(), _userService, reports, review, _budgetService, _finance, _preapprovals,
            authorization, _clock, FixedOrgTimeZone.Madrid, NullLogger<ExpensesController>.Instance, _localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Substitute.For<ITempDataProvider>())
        };
        var file = new FormFile(content, 0, 0, "File", "receipt.pdf")
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };
        await controller.AddLine(reportId, new AddLineInputModel { Description = "Receipt", Amount = 10m }, file);
        controller.TempData[TempDataKeys.ErrorMessage].Should().Be(
            $"{_localizer["Expenses_Flash_AddLineFailed"]} Please select a file.");
        (await _expenseRepo.GetAllAsync())
            .Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddLineAsync_RepositoryFails_LogsError()
    {
        var logger = new CapturingLogger<ExpenseReportService>();

        // A repository returning false is a genuine persistence fault, not user input — it must
        // keep its Error level and stack trace. Only GetByIdAsync is delegated to the real
        // in-memory repository so the draft-editable guard passes and the failure lands on AddLine.
        var failingRepo = Substitute.For<IExpenseRepository>();
        failingRepo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => _expenseRepo.GetByIdAsync(call.Arg<Guid>(), call.Arg<CancellationToken>()));
        failingRepo.AddLineAsync(Arg.Any<Guid>(), Arg.Any<ExpenseLine>(), Arg.Any<CancellationToken>())
            .Returns(false);

        var sut = new ExpenseReportService(failingRepo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, logger, Options.Create(new TravelReimbursementConfig()));

        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await sut.As(Caller, submitter).AddLineAsync(
            id, "Supplies", 25m);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().BeNull("unexpected persistence failures must not expose implementation details");
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
        var error = logger.Entries.Single(e => e.Level == LogLevel.Error);
        error.Exception.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Be("Failed to add line.");
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [HumansFact]
    public async Task TryReadAttachmentAsync_ReadsAttachmentFileFromStorage()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        await using var stream = new MemoryStream([1, 2, 3]);
        var attachIdOutcome = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            id, lineId, "receipt.pdf", "application/pdf", stream);
        attachIdOutcome.Succeeded.Should().BeTrue();
        var attachId = (await _sut.GetAsync(id))!.Lines.Single(l => l.Id == lineId).AttachmentId!.Value;
        var loaded = await _sut.GetAsync(id);

        _fileStorage.TryReadAsync(
                ExpenseReportService.AttachmentKey(attachId, ".pdf"),
                Arg.Any<CancellationToken>())
            .Returns([4, 5, 6]);

        var download = await _sut.TryReadAttachmentAsync(loaded!, attachId);

        download.Should().NotBeNull();
        download.Bytes.Should().Equal(4, 5, 6);
        download.ContentType.Should().Be("application/pdf");
        download.OriginalFileName.Should().Be("receipt.pdf");
    }



    [HumansFact]
    public async Task AttachFileToLineAsync_LineOfOtherReport_Throws()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).Succeeded.Should().BeTrue();
        var wrongLineId = Guid.NewGuid();

        await using var stream = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            id, wrongLineId, "receipt.pdf", "application/pdf", stream);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_LineNotOnReport");
    }

    [HumansTheory]
    [InlineData(false, "before")]
    [InlineData(false, "after")]
    [InlineData(false, "audit")]
    [InlineData(false, "verification")]
    [InlineData(true, "before")]
    [InlineData(true, "after")]
    [InlineData(true, "audit")]
    [InlineData(true, "verification")]
    public async Task AttachmentRemoval_Failures_DeleteOnlyConfirmedUnlinkedFiles(bool removeLine, string failureStage)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var reportId = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Test")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(reportId, "Item", 10m,
            removeLine ? ExpenseLineType.Invoice : ExpenseLineType.Receipt)).LineId!.Value;
        var attachments = new List<ExpenseAttachment> { MakeAttachment(submitter) };
        await _expenseRepo.ReplaceLineAttachmentAsync(reportId, lineId, attachments[0]);
        if (removeLine)
        {
            var proofId = (await _sut.As(Caller, submitter).AddLineAsync(reportId, "Proof", 10m,
                parentLineId: lineId)).LineId!.Value;
            attachments.Add(MakeAttachment(submitter));
            await _expenseRepo.ReplaceLineAttachmentAsync(reportId, proofId, attachments[1]);
        }
        var remainingFiles = attachments.Select(a => ExpenseReportService.AttachmentKey(a.Id, a.Extension))
            .ToHashSet(StringComparer.Ordinal);
        _fileStorage.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            remainingFiles.Remove(call.Arg<string>());
            return Task.CompletedTask;
        });
        var failure = new IOException("Removal dependency failed");
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions);
        if (!string.Equals(failureStage, "audit", StringComparison.Ordinal))
            options.AddInterceptors(new FailRemovalSave(failure, string.Equals(failureStage, "before", StringComparison.Ordinal)));
        var inner = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(options.Options));
        var repository = Substitute.For<IExpenseRepository>();
        repository.GetByIdAsync(reportId, Arg.Any<CancellationToken>()).Returns(call => inner.GetByIdAsync(reportId, call.Arg<CancellationToken>()));
        repository.RemoveLineAsync(reportId, lineId, Arg.Any<CancellationToken>())
            .Returns(call => inner.RemoveLineAsync(reportId, lineId, call.Arg<CancellationToken>()));
        repository.RemoveLineAttachmentAsync(reportId, lineId, Arg.Any<CancellationToken>())
            .Returns(call => inner.RemoveLineAttachmentAsync(reportId, lineId, call.Arg<CancellationToken>()));
        repository.GetReportIdByAttachmentIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            return string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<Guid?>(failure)
                : inner.GetReportIdByAttachmentIdAsync(call.Arg<Guid>(), call.Arg<CancellationToken>());
        });
        if (string.Equals(failureStage, "audit", StringComparison.Ordinal))
            _auditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
                Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>()).Returns(Task.FromException(failure));
        var service = new ExpenseReportService(repository, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));

        var result = removeLine
            ? await service.As(Caller, AsFinance(actor)).RemoveLineAsync(reportId, lineId)
            : await service.As(Caller, AsFinance(actor)).RemoveAttachmentFromLineAsync(reportId, lineId);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().BeNull();
        await using var verify = new ExpensesDbContext(_expensesOptions);
        var beforeCommit = string.Equals(failureStage, "before", StringComparison.Ordinal);
        (await verify.ExpenseAttachments.CountAsync()).Should().Be(beforeCommit ? attachments.Count : 0);
        remainingFiles.Count.Should().Be(beforeCommit || string.Equals(failureStage, "verification", StringComparison.Ordinal)
            ? attachments.Count : 0);
    }

    private sealed class FailRemovalSave(IOException failure, bool beforeCommit) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            beforeCommit ? throw failure : ValueTask.FromResult(result);

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) => throw failure;
    }

    [HumansFact]
    public async Task RemoveAttachmentFromLineAsync_Valid_DeletesWithAudit()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        // Seed attachment directly through repo
        var attach = MakeAttachment(submitter);
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, attach);

        await _sut.As(Caller, submitter).RemoveAttachmentFromLineAsync(id, lineId);

        var loaded = await _sut.GetAsync(id);
        loaded!.Lines[0].AttachmentId.Should().BeNull();

        Received.InOrder(() =>
        {
            _ = _auditLog.LogAsync(
                ExpensesAuditActions.ExpenseAttachmentRemoved,
                "ExpenseReport", id,
                Arg.Any<string>(),
                submitter,
                submitter,
                AuditSubjectTypes.User);
            _ = _fileStorage.DeleteAsync(
                $"uploads/expense-attachments/{attach.Id}{attach.Extension}",
                CancellationToken.None);
        });
    }

    [HumansFact]
    public async Task RemoveAttachmentFromLineAsync_Disconnect_StillCleansUp()
    {
        SetupActiveYear();
        using var request = new CancellationTokenSource();
        var interceptor = new DisconnectAfterCommit(request);
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions).AddInterceptors(interceptor).Options;
        var factory = new TestDbContextFactory<ExpensesDbContext>(options);
        var repo = new ExpenseRepository(factory);
        var service = new ExpenseReportService(repo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        var actor = Guid.NewGuid();
        var id = (await service.As(Caller, actor).CreateDraftAsync(actor, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await service.As(Caller, actor).AddLineAsync(id, "Item", 10m)).LineId!.Value;
        var attachment = MakeAttachment(actor);
        await repo.ReplaceLineAttachmentAsync(id, lineId, attachment);
        interceptor.Armed = true;

        var result = await service.As(Caller, actor).RemoveAttachmentFromLineAsync(id, lineId, request.Token);

        result.Succeeded.Should().BeTrue();
        request.IsCancellationRequested.Should().BeTrue();
        await using var db = await factory.CreateDbContextAsync();
        (await db.ExpenseLines.AsNoTracking().SingleAsync(l => l.Id == lineId)).AttachmentId.Should().BeNull();
        (await db.ExpenseAttachments.AsNoTracking().AnyAsync(a => a.Id == attachment.Id)).Should().BeFalse();
        await _auditLog.Received(1).LogAsync(ExpensesAuditActions.ExpenseAttachmentRemoved,
            "ExpenseReport", id, Arg.Any<string>(), actor, actor, AuditSubjectTypes.User);
        await _fileStorage.Received(1).DeleteAsync(
            ExpenseReportService.AttachmentKey(attachment.Id, attachment.Extension), CancellationToken.None);
    }

    [HumansFact]
    public async Task RemoveAttachmentFromLineAsync_IsIdempotent_WhenNoAttachment()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        // No attachment on the line — should not throw
        var act = async () => await _sut.As(Caller, submitter).RemoveAttachmentFromLineAsync(id, lineId);
        await act.Should().NotThrowAsync();
        await _fileStorage.DidNotReceiveWithAnyArgs().DeleteAsync(null!, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AddLineAsync_ProofUnderInvoice_ExcludedFromTotal()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var invoiceId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Invoice 2026-042", 1000m, ExpenseLineType.Invoice)).LineId!.Value;

        (await _sut.As(Caller, submitter).AddLineAsync(id, "Timber", 400m, parentLineId: invoiceId)).Succeeded.Should().BeTrue();

        var loaded = await _sut.GetAsync(id);
        loaded!.Total.Should().Be(1000m);
        loaded.Lines.Should().HaveCount(2);
        loaded.Lines.Single(l => l.ParentLineId is not null).ParentLineId.Should().Be(invoiceId);
    }

    [HumansFact]
    public async Task AddLineAsync_ProofUnderNonInvoice_Throws()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var receiptId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Plain receipt", 50m)).LineId!.Value;

        var result = await _sut.As(Caller, submitter).AddLineAsync(id, "Proof", 10m, parentLineId: receiptId);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_ProofRowsRequireInvoice");
    }

    [HumansFact]
    public async Task AddLineAsync_ProofParentMissing_Throws()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.As(Caller, submitter).AddLineAsync(id, "Proof", 10m, parentLineId: Guid.NewGuid());
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_ParentLineNotFound");
    }

    [HumansTheory]
    [InlineData("line-save", false)]
    [InlineData("line-save", true)]
    [InlineData("audit", false)]
    [InlineData("audit", true)]
    [InlineData("rollback-ack", false)]
    [InlineData("rollback-ack", true)]
    [InlineData("attachment-rollback", true)]
    public async Task AddLineAsync_CompoundAddFails_LeavesNothingBehind(
        string failureStage, bool withFile)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var reportId = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Test")).ReportId!.Value;
        var files = new HashSet<string>(StringComparer.Ordinal);
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            files.Add(call.Arg<string>());
            return Task.CompletedTask;
        });
        _fileStorage.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            files.Remove(call.Arg<string>());
            return Task.CompletedTask;
        });
        var acknowledgement = new FailAfterCommit { Armed = string.Equals(failureStage, "line-save", StringComparison.Ordinal) };
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions).AddInterceptors(acknowledgement).Options;
        var inner = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(options));
        var repository = Substitute.For<IExpenseRepository>();
        repository.GetByIdAsync(reportId, Arg.Any<CancellationToken>()).Returns(call => inner.GetByIdAsync(reportId, call.Arg<CancellationToken>()));
        repository.AddLineAsync(reportId, Arg.Any<ExpenseLine>(), Arg.Any<CancellationToken>())
            .Returns(call => inner.AddLineAsync(reportId, call.Arg<ExpenseLine>(), call.Arg<CancellationToken>()));
        repository.RemoveLineAsync(reportId, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => inner.RemoveLineAsync(reportId, call.ArgAt<Guid>(1), call.Arg<CancellationToken>()));
        var failure = new IOException("Compound add failed");
        var replacements = 0;
        repository.ReplaceLineAttachmentAsync(reportId, Arg.Any<Guid>(), Arg.Any<ExpenseAttachment?>(), Arg.Any<CancellationToken>(),
                Arg.Any<(Instant, string?, Guid?, Instant?)?>())
            .Returns(call =>
            {
                if (++replacements == 2 && string.Equals(failureStage, "attachment-rollback", StringComparison.Ordinal))
                    throw new IOException("Attachment rollback failed");
                return inner.ReplaceLineAttachmentAsync(reportId, call.ArgAt<Guid>(1), call.Arg<ExpenseAttachment?>(), call.Arg<CancellationToken>());
            });
        repository.GetReportIdByAttachmentIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => inner.GetReportIdByAttachmentIdAsync(call.Arg<Guid>(), call.Arg<CancellationToken>()));
        var failingAction = string.Equals(failureStage, "attachment-rollback", StringComparison.Ordinal)
            ? ExpensesAuditActions.ExpenseAttachmentUploaded : ExpensesAuditActions.ExpenseEditedOnBehalf;
        _auditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
            Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>()).Returns(call =>
        {
            if (call.Arg<AuditActionDefinition>() == failingAction)
            {
                acknowledgement.Armed = string.Equals(failureStage, "rollback-ack", StringComparison.Ordinal);
                throw failure;
            }
            return Task.CompletedTask;
        });
        var service = new ExpenseReportService(repository, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        using var content = new MemoryStream([1, 2, 3]);

        var result = await service.As(Caller, AsFinance(actor)).AddLineAsync(reportId, "Receipt", 10m,
            file: withFile ? new ExpenseFileUpload("receipt.pdf", "application/pdf", content) : null);

        result.Succeeded.Should().BeFalse();
        result.LineId.Should().BeNull();
        await using var verify = new ExpensesDbContext(_expensesOptions);
        (await verify.ExpenseLines.CountAsync()).Should().Be(0);
        (await verify.ExpenseAttachments.CountAsync()).Should().Be(0);
        (await verify.ExpenseReports.SingleAsync()).Total.Should().Be(0m);
        files.Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddLineAsync_WithFile_CreatesAttachment()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;

        using var content = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Timber", 40m,
            file: new ExpenseFileUpload("receipt.pdf", "application/pdf", content));

        result.Succeeded.Should().BeTrue();
        result.LineId.Should().NotBeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Single().AttachmentId.Should().NotBeNull();
        loaded.Lines.Single().Attachment!.OriginalFileName.Should().Be("receipt.pdf");
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf,
            ExpensesAuditSubjectTypes.Report, id,
            Arg.Is<string>(description => description.StartsWith("Added line")),
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task AddNoReceiptLine_OnBehalf_SubmitsWithoutFile()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.As(Caller, AsFinance(admin)).AddNoReceiptLineAsync(id, "Gas canister", 12.50m, " Cash, no ticket ");

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        var line = (await _sut.GetAsync(id))!.Lines.Single();
        line.LineType.Should().Be(ExpenseLineType.NoReceipt);
        line.NoReceiptReason.Should().Be("Cash, no ticket");
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf, ExpensesAuditSubjectTypes.Report, id,
            Arg.Is<string>(d => d.Contains("no-receipt", StringComparison.Ordinal) && d.Contains("Cash, no ticket", StringComparison.Ordinal)),
            admin, member, AuditSubjectTypes.User);
        SetupUser(member, "Bob", "ES1234");
        (await _sut.As(Caller, admin).SubmitAsync(id)).Succeeded.Should().BeTrue();
    }

    [HumansFact]
    public async Task AddNoReceiptLine_AdminOwnReport_Allowed()
    {
        SetupActiveYear();
        var admin = AsFinance(Guid.NewGuid());
        var id = (await _sut.As(Caller, admin).CreateDraftAsync(admin, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.As(Caller, admin).AddNoReceiptLineAsync(id, "Gas", 12m, "Cash");

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        (await _sut.GetAsync(id))!.Lines.Single().LineType.Should().Be(ExpenseLineType.NoReceipt);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddNoReceiptLine_NotFinanceAdmin_Refused(bool ownReport)
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var other = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var actor = ownReport ? member : other;
        _callerRoles.IsUserAdminAsync(actor, Arg.Any<CancellationToken>()).Returns(false);

        var act = () => _sut.As(Caller, actor).AddNoReceiptLineAsync(id, "Gas", 12m, "Cash");

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await _sut.As(Caller, member).GetAsync(id))!.Lines.Should().BeEmpty();
    }

    [HumansFact]
    public async Task UpdateLine_NoReceiptLine_UpdatesReason()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        await _sut.As(Caller, AsFinance(Guid.NewGuid())).AddNoReceiptLineAsync(id, "Gas", 12m, "Cash");
        var lineId = (await _sut.GetAsync(id))!.Lines.Single().Id;

        var result = await _sut.As(Caller, member).UpdateLineAsync(id, lineId, "Gas", 15m, " Lost the ticket ");

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        var line = (await _sut.GetAsync(id))!.Lines.Single();
        line.Amount.Should().Be(15m);
        line.NoReceiptReason.Should().Be("Lost the ticket");
    }

    [HumansFact]
    public async Task UpdateLine_NoReceiptBlankReason_Refused()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        await _sut.As(Caller, AsFinance(Guid.NewGuid())).AddNoReceiptLineAsync(id, "Gas", 12m, "Cash");
        var lineId = (await _sut.GetAsync(id))!.Lines.Single().Id;

        var result = await _sut.As(Caller, member).UpdateLineAsync(id, lineId, "Gas", 15m, " ");

        result.Error!.ResourceKey.Should().Be("Expenses_Validation_NoReceiptReasonRequired");
        (await _sut.GetAsync(id))!.Lines.Single().Amount.Should().Be(12m);
    }

    [HumansFact]
    public async Task AddLineAsync_RollsBackLine_WhenUploadFailsAfterCreation()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("disk full"));

        using var content = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Timber", 40m,
            file: new ExpenseFileUpload("receipt.pdf", "application/pdf", content));

        result.Succeeded.Should().BeFalse();
        result.LineId.Should().BeNull();
        // The form retries the whole add — a leftover line would duplicate on retry.
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Should().BeEmpty();
        loaded.Total.Should().Be(0m);
        await _auditLog.DidNotReceive().LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AddLineAsync_CancelledUpload_RollsBackWithLiveToken()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        using var uploadCancellation = new CancellationTokenSource();
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await uploadCancellation.CancelAsync();
                await Task.FromCanceled(call.Arg<CancellationToken>());
            });

        using var content = new MemoryStream([1, 2, 3]);
        var action = () => _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Timber", 40m,
            file: new ExpenseFileUpload("receipt.pdf", "application/pdf", content),
            ct: uploadCancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Should().BeEmpty();
        await _auditLog.DidNotReceive().LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddLineAsync_NameLookupFails_KeepsEdit(bool withFile)
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        _userService.GetUserInfoAsync(member, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(Task.FromException<UserInfo?>(
                new IOException("member lookup unavailable"))));
        using var content = new MemoryStream([1, 2, 3]);

        var result = await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Timber", 40m,
            file: withFile ? new ExpenseFileUpload("receipt.pdf", "application/pdf", content) : null);

        result.Succeeded.Should().BeTrue();
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Should().ContainSingle(l => l.Id == result.LineId);
        loaded.Total.Should().Be(40m);
        loaded.Lines.Single().AttachmentId.HasValue.Should().Be(withFile);
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf, ExpensesAuditSubjectTypes.Report, id,
            Arg.Is<string>(description => description.Contains(member.ToString())),
            admin, member, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task RemoveLineAsync_NameLookupFails_StillCleansFile()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, member).AddLineAsync(
            id, "Timber", 40m)).LineId!.Value;
        var attachment = MakeAttachment(member);
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, attachment);
        _userService.GetUserInfoAsync(member, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(Task.FromException<UserInfo?>(
                new IOException("member lookup unavailable"))));

        var result = await _sut.As(Caller, AsFinance(admin)).RemoveLineAsync(id, lineId);

        result.Succeeded.Should().BeTrue();
        (await _sut.GetAsync(id))!.Lines.Should().BeEmpty();
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf, ExpensesAuditSubjectTypes.Report, id,
            Arg.Is<string>(description => description.Contains(member.ToString())),
            admin, member, AuditSubjectTypes.User);
        await _fileStorage.Received(1).DeleteAsync(
            ExpenseReportService.AttachmentKey(attachment.Id, attachment.Extension), CancellationToken.None);
    }

    [HumansFact]
    public async Task AddLineAsync_AttachmentAuditFailure_DeletesStoredFile()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        string? storedKey = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                storedKey = call.Arg<string>();
                return Task.CompletedTask;
            });
        _auditLog.LogAsync(
                ExpensesAuditActions.ExpenseAttachmentUploaded,
                Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
                Arg.Any<Guid?>(), Arg.Any<string?>())
            .ThrowsAsync(new IOException("audit unavailable"));

        using var content = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Timber", 40m,
            file: new ExpenseFileUpload("receipt.pdf", "application/pdf", content));

        result.Succeeded.Should().BeFalse();
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Should().BeEmpty();
        await _fileStorage.Received(1).DeleteAsync(
            storedKey!, CancellationToken.None);
        await _auditLog.DidNotReceive().LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttachFileToLineAsync_Replacement_RemovesOldFile(bool cleanupFails)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Timber", 40m)).LineId!.Value;
        var previous = MakeAttachment(submitter);
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, previous);
        var previousKey = ExpenseReportService.AttachmentKey(previous.Id, previous.Extension);
        _fileStorage.DeleteAsync(previousKey, CancellationToken.None).Returns(async _ =>
        {
            await using var db = new ExpensesDbContext(_expensesOptions);
            (await db.ExpenseAttachments.AnyAsync(a => a.Id == previous.Id)).Should().BeFalse();
            await _auditLog.Received(1).LogAsync(ExpensesAuditActions.ExpenseAttachmentUploaded,
                "ExpenseReport", id, Arg.Any<string>(), submitter, submitter, AuditSubjectTypes.User);
            if (cleanupFails) throw new IOException("file cleanup unavailable");
        });

        using var content = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(id, lineId,
            "replacement.pdf", "application/pdf", content);

        result.Succeeded.Should().BeTrue();
        await using var context = new ExpensesDbContext(_expensesOptions);
        var replacement = (await context.ExpenseAttachments.ToListAsync()).Should().ContainSingle().Subject;
        replacement.Id.Should().NotBe(previous.Id);
        (await _sut.GetAsync(id))!.Lines.Single().AttachmentId.Should().Be(replacement.Id);
        await _fileStorage.Received(1).DeleteAsync(previousKey, CancellationToken.None);
    }

    [HumansFact]
    public async Task AttachFileToLineAsync_SaveThrows_RestoresPreviousFile()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Timber", 40m)).LineId!.Value;
        var previous = MakeAttachment(submitter);
        previous.HoldedUploadedAt = _clock.GetCurrentInstant();
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, previous);
        var interceptor = new FailAfterCommit();
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions)
            .AddInterceptors(interceptor).Options;
        var repo = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(options));
        var service = new ExpenseReportService(repo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        string? newKey = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call => { newKey = call.Arg<string>(); return Task.CompletedTask; });
        interceptor.Armed = true;

        using var content = new MemoryStream([1, 2, 3]);
        var result = await service.As(Caller, submitter).AttachFileToLineAsync(id, lineId,
            "replacement.pdf", "application/pdf", content);

        result.Succeeded.Should().BeFalse();
        (await service.GetAsync(id))!.Lines.Single().AttachmentId.Should().Be(previous.Id);
        await using var context = new ExpensesDbContext(_expensesOptions);
        (await context.ExpenseAttachments.ToListAsync()).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(previous);
        await _fileStorage.Received(1).DeleteAsync(newKey!, CancellationToken.None);
        await _fileStorage.DidNotReceive().DeleteAsync(
            ExpenseReportService.AttachmentKey(previous.Id, previous.Extension), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, "after")]
    [InlineData(true, "after")]
    [InlineData(false, "before")]
    [InlineData(true, "before")]
    [InlineData(false, "verification")]
    [InlineData(true, "verification")]
    public async Task AttachmentRollback_UncertainSave_DeletesOnlyConfirmedUnlinkedUpload(bool replacing, string failureStage)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Test")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Receipt", 40m)).LineId!.Value;
        var previous = replacing ? MakeAttachment(submitter) : null;
        if (previous is not null) await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, previous);
        var acknowledgement = new FailAfterCommit();
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions).AddInterceptors(acknowledgement).Options;
        var inner = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(options));
        var repository = Substitute.For<IExpenseRepository>();
        repository.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(call => inner.GetByIdAsync(id, call.Arg<CancellationToken>()));
        var replacements = 0;
        repository.ReplaceLineAttachmentAsync(id, lineId, Arg.Any<ExpenseAttachment?>(), Arg.Any<CancellationToken>(),
            Arg.Any<(Instant, string?, Guid?, Instant?)?>()).Returns(call =>
            {
                if (++replacements == 2 && string.Equals(failureStage, "before", StringComparison.Ordinal))
                    throw new IOException("Rollback unavailable");
                return inner.ReplaceLineAttachmentAsync(id, lineId, call.Arg<ExpenseAttachment?>(), call.Arg<CancellationToken>());
            });
        repository.GetReportIdByAttachmentIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            return string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<Guid?>(new IOException("Verification unavailable"))
                : inner.GetReportIdByAttachmentIdAsync(call.Arg<Guid>(), call.Arg<CancellationToken>());
        });
        _auditLog.LogAsync(ExpensesAuditActions.ExpenseAttachmentUploaded, Arg.Any<string>(), id,
            Arg.Any<string>(), submitter, submitter, AuditSubjectTypes.User).Returns(_ =>
            {
                acknowledgement.Armed = !string.Equals(failureStage, "before", StringComparison.Ordinal);
                throw new IOException("Upload audit unavailable");
            });
        string? uploadedKey = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call => { uploadedKey = call.Arg<string>(); return Task.CompletedTask; });
        var service = new ExpenseReportService(repository, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        using var content = new MemoryStream([1, 2, 3]);

        var result = await service.As(Caller, submitter).AttachFileToLineAsync(id, lineId,
            "receipt.pdf", "application/pdf", content);

        result.Succeeded.Should().BeFalse();
        var report = (await inner.GetByIdAsync(id))!;
        if (string.Equals(failureStage, "before", StringComparison.Ordinal))
            (report.Lines.Single().AttachmentId != previous?.Id).Should().BeTrue();
        else
            report.Lines.Single().AttachmentId.Should().Be(previous?.Id);
        await _fileStorage.Received(string.Equals(failureStage, "after", StringComparison.Ordinal) ? 1 : 0)
            .DeleteAsync(uploadedKey!, CancellationToken.None);
        if (previous is not null)
            await _fileStorage.DidNotReceive().DeleteAsync(ExpenseReportService.AttachmentKey(previous.Id, previous.Extension), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AttachFileToLineAsync_FailedReplacement_RestoresPreviousAttachment()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Timber", 40m)).LineId!.Value;
        var previousAttachment = MakeAttachment(submitter);
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, previousAttachment);
        string? replacementKey = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                replacementKey = call.Arg<string>();
                return Task.CompletedTask;
            });
        _auditLog.LogAsync(
                ExpensesAuditActions.ExpenseAttachmentUploaded,
                Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
                Arg.Any<Guid?>(), Arg.Any<string?>())
            .ThrowsAsync(new IOException("audit unavailable"));

        using var content = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            id, lineId,
            "replacement.pdf", "application/pdf", content);

        result.Succeeded.Should().BeFalse();
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Single().AttachmentId.Should().Be(previousAttachment.Id);
        await using var ctx = new ExpensesDbContext(_expensesOptions);
        (await ctx.ExpenseAttachments.ToListAsync())
            .Should().ContainSingle(attachment => attachment.Id == previousAttachment.Id);
        await _fileStorage.Received(1).DeleteAsync(replacementKey!, CancellationToken.None);
        await _fileStorage.DidNotReceive().DeleteAsync(
            ExpenseReportService.AttachmentKey(previousAttachment.Id, previousAttachment.Extension),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AddLineAsync_WithBadFile_CreatesNothing()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        using var content = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AddLineAsync(
            id, "Timber", 40m,
            file: new ExpenseFileUpload("virus.exe", "application/octet-stream", content));

        result.Succeeded.Should().BeFalse();
        result.LineId.Should().BeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddLineAsync_RejectsTravelTypes()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.As(Caller, submitter).AddLineAsync(id, "Trip", 26m, ExpenseLineType.Mileage);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_OnlyReceiptAndInvoiceLines");
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveLineAsync_InvoiceLine_RemovesProofsWithFiles(bool cancelAtAudit)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var invoiceId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Invoice", 1000m, ExpenseLineType.Invoice)).LineId!.Value;
        var proofId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Timber", 400m, parentLineId: invoiceId)).LineId!.Value;

        var proofAttachment = MakeAttachment(submitter);
        await _expenseRepo.ReplaceLineAttachmentAsync(id, proofId, proofAttachment);

        using var cancellation = new CancellationTokenSource();
        _userService.GetUserInfoAsync(submitter, Arg.Any<CancellationToken>()).Returns(
            call => new ValueTask<UserInfo?>(ReadMemberAsync(call.ArgAt<CancellationToken>(1))));
        async Task<UserInfo?> ReadMemberAsync(CancellationToken readCt)
        {
            if (cancelAtAudit) await cancellation.CancelAsync();
            readCt.ThrowIfCancellationRequested();
            return null;
        }
        var fileDeleted = false;
        var auditBeforeCleanup = false;
        _fileStorage.DeleteAsync(
            $"uploads/expense-attachments/{proofAttachment.Id}{proofAttachment.Extension}",
            Arg.Any<CancellationToken>()).Returns(async call =>
        {
            auditBeforeCleanup = _auditLog.ReceivedCalls().Any(c =>
                Equals(c.GetArguments()[0], ExpensesAuditActions.ExpenseEditedOnBehalf));
            if (!cancelAtAudit) await cancellation.CancelAsync();
            call.ArgAt<CancellationToken>(1).ThrowIfCancellationRequested();
            fileDeleted = true;
        });

        await _sut.As(Caller, AsFinance(Guid.NewGuid())).RemoveLineAsync(id, invoiceId, cancellation.Token);

        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Should().BeEmpty();
        loaded.Total.Should().Be(0m);
        auditBeforeCleanup.Should().BeTrue();
        fileDeleted.Should().BeTrue();
        await _fileStorage.Received(1).DeleteAsync(
            $"uploads/expense-attachments/{proofAttachment.Id}{proofAttachment.Extension}",
            CancellationToken.None);
    }

    [HumansFact]
    public async Task SubmitAsync_Throws_WhenInvoiceLineHasNoAttachment()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        (await _sut.As(Caller, submitter).AddLineAsync(id, "Invoice, no file", 1000m, ExpenseLineType.Invoice)).Succeeded.Should().BeTrue();
        SetupUser(submitter, "Bob", "ES1234");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_ReceiptInvoiceNeedAttachment");
    }

    [HumansFact]
    public async Task SubmitAsync_Throws_WhenProofRowHasNoAttachment()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var invoiceId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Invoice", 1000m, ExpenseLineType.Invoice)).LineId!.Value;
        var invoiceFile = MakeAttachment(submitter);
        await _expenseRepo.ReplaceLineAttachmentAsync(id, invoiceId, invoiceFile);
        (await _sut.As(Caller, submitter).AddLineAsync(id, "Proof, no file", 400m, parentLineId: invoiceId)).Succeeded.Should().BeTrue();
        SetupUser(submitter, "Bob", "ES1234");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_ReceiptInvoiceNeedAttachment");
    }

    [HumansFact]
    public async Task SubmitAsync_Refuses_WhenSubjectIsBlank()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "   ")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 100m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));
        SetupUser(submitter, "Alice Tester", "ES9121000418450200051332");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_SubjectRequired");
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Draft);
    }

    [HumansTheory]
    [InlineData("", "Tester", false)]
    [InlineData("Alice", " ", false)]
    [InlineData(" ", "Tester", true)]
    [InlineData("Alice", "", true)]
    public async Task SubmitAsync_RequiresBothSubmitterLegalNames(
        string firstName, string lastName, bool financeAdmin)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var actor = financeAdmin ? Guid.NewGuid() : submitter;
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber,
            "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 100m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));
        _userService.GetUserInfoAsync(submitter, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(submitter, UserFixtures.Profile(), firstName: firstName, lastName: lastName));
        _finance.GetIbanAsync(submitter, Arg.Any<CancellationToken>()).Returns("ES9121000418450200051332");
        if (financeAdmin)
            SetupUser(actor, "Finance Admin", "ES9121000418450200051332");

        var result = await _sut.As(Caller, actor).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_SubmitterNeedsFirstAndLastName");
        var loaded = (await _sut.GetAsync(id))!;
        loaded.Status.Should().Be(ExpenseReportStatus.Draft);
        loaded.PayeeName.Should().BeEmpty();
        loaded.PayeeIban.Should().BeEmpty();
        loaded.SubmittedAt.Should().BeNull();
        _auditLog.ReceivedCalls().Should().NotContain(call =>
            Equals(call.GetArguments()[0], ExpensesAuditActions.ExpenseSubmit));
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(256)]
    public async Task SubmitAsync_FlipsToSubmitted_SnapshotsPayeeData(int namePartLength)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 100m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));

        var legalName = namePartLength == 0
            ? "Alice Tester" : $"{new string('A', namePartLength)} {new string('B', namePartLength)}";
        SetupUser(submitter, legalName, "ES9121000418450200051332");

        var ok = (await _sut.As(Caller, submitter).SubmitAsync(id)).Succeeded;

        ok.Should().BeTrue();
        var loaded = await _sut.GetAsync(id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Submitted);
        loaded.PayeeName.Should().Be(legalName);
        // InMemory does not enforce varchar bounds; the complete snapshot must fit production storage.
        await using var context = new ExpensesDbContext(_expensesOptions);
        var payeeNameMapping = context.Model.FindEntityType(typeof(ExpenseReport))!
            .FindProperty(nameof(ExpenseReport.PayeeName))!;
        loaded.PayeeName.Length.Should().BeLessThanOrEqualTo(payeeNameMapping.GetMaxLength() ?? int.MaxValue);
        loaded.PayeeIban.Should().Be("ES9121000418450200051332");
        loaded.SubmittedAt.Should().Be(FakeNow);
    }

    [HumansFact]
    public async Task SubmitAsync_Throws_WhenNoLines()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        SetupUser(submitter, "Bob", "ES1234");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_ReportNeedsLine");
    }

    [HumansFact]
    public async Task SubmitAsync_Throws_WhenLineHasNoAttachment()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        (await _sut.As(Caller, submitter).AddLineAsync(id, "No attachment line", 50m)).Succeeded.Should().BeTrue();
        SetupUser(submitter, "Bob", "ES1234");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_ReceiptInvoiceNeedAttachment");
    }

    [HumansFact]
    public async Task SubmitAsync_Throws_WhenSubmitterHasNoIban()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 50m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));

        // Profile with no IBAN
        _userService.GetUserInfoAsync(submitter, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(submitter, UserFixtures.Profile()));

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);
        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_SubmitterNeedsIban");
    }

    [HumansFact]
    public async Task SubmitAsync_WritesAudit_AfterSave()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 100m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));
        SetupUser(submitter, "Alice", "ES9121000418450200051332");

        (await _sut.As(Caller, submitter).SubmitAsync(id)).Succeeded.Should().BeTrue();

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseSubmit,
            "ExpenseReport", id,
            Arg.Any<string>(),
            submitter,
            submitter,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task SubmitAsync_ReturnsSuccess_WhenReportSubmitted()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Item", 100m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));
        SetupUser(submitter, "Alice Tester", "ES9121000418450200051332");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansFact]
    public async Task SubmitAsync_OnAReportNoLongerADraft_IsDenied()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = Guid.NewGuid();
        await SeedReportWithStatusAsync(id, submitter, category.Id, Guid.NewGuid(), ExpenseReportStatus.Submitted);

        var act = () => _sut.As(Caller, submitter).SubmitAsync(id);

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansFact]
    public async Task SubmitAsync_ReturnsFailure_WhenLineHasNoAttachment()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        (await _sut.As(Caller, submitter).AddLineAsync(id, "No attachment line", 50m)).Succeeded.Should().BeTrue();
        SetupUser(submitter, "Bob", "ES1234");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_ReceiptInvoiceNeedAttachment");
    }

    [HumansFact]
    public async Task SubmitAsync_OnlyMileageLine_Succeeds()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        await _sut.AddMileageLineAsync(id, "Berlin", "Barcelona", 100m);
        SetupUser(submitter, "Alice Tester", "ES9121000418450200051332");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeTrue();
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansFact]
    public async Task SubmitAsync_Fails_WhenReceiptLineHasNoAttachment()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        await _sut.As(Caller, submitter).AddLineAsync(id, "Tent", 50m); // Receipt line, no attachment
        SetupUser(submitter, "Alice Tester", "ES9121000418450200051332");

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
    }

    [HumansFact]
    public async Task SubmitAsync_ValidationFails_LogsWarning()
    {
        var logger = new CapturingLogger<ExpenseReportService>();
        var sut = new ExpenseReportService(_expenseRepo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, logger, Options.Create(new TravelReimbursementConfig()));

        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        (await sut.As(Caller, submitter).AddLineAsync(id, "No attachment line", 50m)).Succeeded.Should().BeTrue(); // Receipt line, no attachment
        SetupUser(submitter, "Bob", "ES1234");

        var result = await sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning,
            because: "a validation rejection is an expected, user-driven outcome, not a fault");
        var warning = logger.Entries.Single(e => e.Level == LogLevel.Warning);
        warning.Exception.Should().BeNull("no stack trace should be logged for a validation rejection");
        warning.Message.Should().Contain(id.ToString(),
            because: "the caller's structured identifiers (report ID) must survive into the warning");
        warning.Message.Should().Contain("Expenses_Validation_ReceiptInvoiceNeedAttachment");
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }

    [HumansFact]
    public async Task SubmitAsync_GenuineFault_LogsError()
    {
        var logger = new CapturingLogger<ExpenseReportService>();
        var sut = new ExpenseReportService(_expenseRepo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, logger, Options.Create(new TravelReimbursementConfig()));

        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await sut.As(Caller, submitter).AddLineAsync(id, "Item", 50m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));

        // A dependency throwing plain InvalidOperationException for a genuine runtime fault —
        // NOT the service's own ExpenseValidationException — must still log at Error with the
        // exception attached, not be misclassified as a validation rejection.
        _userService.GetUserInfoAsync(submitter, Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("IUserWrite: profile cache not initialized"));

        var result = await sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().BeNull("the controller has a localized fallback for unexpected faults");
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error,
            because: "a dependency fault (even one thrown as InvalidOperationException) is not a validation rejection");
        var error = logger.Entries.Single(e => e.Level == LogLevel.Error);
        error.Exception.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Be("IUserWrite: profile cache not initialized");
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [HumansTheory]
    [InlineData("submit", false)]
    [InlineData("iban", true)]
    [InlineData("iban", false)]
    public async Task MemberMutation_CancellationIsPreservedOnlyWhenCallerCancelled(
        string operation, bool callerCancelled)
    {
        var logger = new CapturingLogger<ExpenseReportService>();
        var sut = new ExpenseReportService(_expenseRepo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, logger, Options.Create(new TravelReimbursementConfig()));
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        using var cancellation = new CancellationTokenSource();
        var exception = new OperationCanceledException(cancellation.Token);
        if (string.Equals(operation, "submit", StringComparison.Ordinal))
        {
            var lineId = (await sut.As(Caller, submitter).AddLineAsync(id, "Item", 50m)).LineId!.Value;
            await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));
            _userService.GetUserInfoAsync(submitter, cancellation.Token).Throws(exception);
        }
        else
        {
            _financeWrite.SetIbanAsync(submitter, "ES9121000418450200051332", cancellation.Token)
                .Throws(_ =>
                {
                    if (callerCancelled) cancellation.Cancel();
                    return exception;
                });
        }
        logger.Entries.Clear();
        Func<Task> action = async () =>
        {
            if (string.Equals(operation, "submit", StringComparison.Ordinal))
                (await sut.As(Caller, submitter).SubmitAsync(id, cancellation.Token))
                    .Succeeded.Should().BeFalse();
            else
                (await sut.As(Caller, submitter).SaveSubmitterIbanAsync(id,
                    "ES9121000418450200051332", cancellation.Token))
                    .Succeeded.Should().BeFalse();
        };
        if (callerCancelled)
        {
            var thrown = await action.Should().ThrowAsync<OperationCanceledException>();
            thrown.Which.Should().BeSameAs(exception);
            logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        }
        else
        {
            await action();
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Exception == exception);
        }
    }

    [HumansFact]
    public async Task WithdrawAsync_FlipsToWithdrawn()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        var ok = (await _sut.As(Caller, submitter).WithdrawAsync(reportId)).Succeeded;
        ok.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Withdrawn);
    }

    [HumansFact]
    public async Task WithdrawAsync_FlipsCoordinatorEndorsedToWithdrawn()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.CoordinatorEndorsed);

        (await _sut.As(Caller, submitter).WithdrawAsync(reportId))
            .Succeeded.Should().BeTrue();

        (await _sut.GetAsync(reportId))!.Status
            .Should().Be(ExpenseReportStatus.Withdrawn);
    }

    [HumansFact]
    public async Task WithdrawAsync_RefusesApproved_WithoutAudit()
    {
        // Approval has already queued the Holded push; withdrawing would leave the booking behind.
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Approved);

        var result = await _sut.As(Caller, submitter).WithdrawAsync(reportId);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Flash_WithdrawFailed");
        (await _sut.GetAsync(reportId))!.Status
            .Should().Be(ExpenseReportStatus.Approved);
        await _auditLog.DidNotReceiveWithAnyArgs().LogAsync(
            null!, null!, Guid.Empty, null!, Guid.Empty);
    }

    [HumansFact]
    public async Task WithdrawAsync_WritesAudit_AfterSave()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        (await _sut.As(Caller, submitter).WithdrawAsync(reportId)).Succeeded.Should().BeTrue();

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseWithdraw,
            "ExpenseReport", reportId,
            Arg.Any<string>(),
            submitter);
    }
    [HumansFact]
    public async Task WithdrawAsync_ReturnsSuccess_WhenReportWithdrawn()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        var result = await _sut.As(Caller, submitter).WithdrawAsync(reportId);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Withdrawn);
    }

    [HumansFact]
    public async Task WithdrawAsync_ReturnsFailure_WhenNotSubmitter()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var other = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        var result = await _sut.As(Caller, other).WithdrawAsync(reportId);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_OnlySubmitterCanWithdraw");
    }

    [HumansFact]
    public async Task SaveSubmitterIbanAsync_ReturnsSuccess_WhenIbanSaved()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Draft);
        _financeWrite
            .SetIbanAsync(submitter, "ES9121000418450200051332", Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await _sut.As(Caller, submitter).SaveSubmitterIbanAsync(reportId, "ES91 2100 0418 4502 0005 1332");

        result.Succeeded.Should().BeTrue();
        result.MessageKey.Should().Be("Expenses_Iban_Saved");
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.IbanSet,
            ExpensesAuditSubjectTypes.Profile,
            submitter,
            "IBAN set",
            submitter,
            submitter,
            AuditSubjectTypes.User);
    }

    [HumansTheory]
    [InlineData("not-an-iban")]
    [InlineData("ESAA00000000000000000060")]
    [InlineData("FR14É0000000000000000000085")]
    [InlineData("ES91٢1000418450200051332")]
    public async Task SaveSubmitterIbanAsync_ReturnsValidationFailure_WhenIbanInvalid(string iban)
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Draft);

        var result = await _sut.As(Caller, submitter).SaveSubmitterIbanAsync(reportId, iban);

        result.Succeeded.Should().BeFalse();
        result.IsValidationError.Should().BeTrue();
        result.MessageKey.Should().Be("Expenses_Iban_InvalidFormat");
        await _financeWrite.DidNotReceive().SetIbanAsync(
            Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateDraftAsync_OnBehalf_MemberIsSubmitter()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        SetupUser(member, "Dani Member", "ES9121000418450200051332");

        var id = (await _sut.As(Caller, admin).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var loaded = await _sut.GetAsync(id);
        loaded!.SubmitterUserId.Should().Be(member, "the report belongs to the member, not the admin who filed it");
        // relatedEntityId is what carries the entry into the *member's* GDPR export — the entity is
        // the report and the actor is the admin, so without it the row never reaches its subject.
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseCreatedOnBehalf,
            ExpensesAuditSubjectTypes.Report, id,
            Arg.Is<string>(d => d.Contains("Dani Member")),
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task UpdateDraftAsync_OnBehalfEndorsed_Succeeds()
    {
        // A finance admin's edit window covers the statuses a report can still be corrected in,
        // and correcting one does not send it back a step — the endorsement stands.
        var (year, category) = SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, member, category.Id, year.Id,
            ExpenseReportStatus.CoordinatorEndorsed);

        await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(reportId, CategoryAccountNumber, "corrected");

        var loaded = await _sut.GetAsync(reportId);
        loaded!.Note.Should().Be("corrected");
        loaded.Status.Should().Be(ExpenseReportStatus.CoordinatorEndorsed);
    }

    [HumansFact]
    public async Task UpdateDraftAsync_PendingReport_KeepsBudgetYear()
    {
        // The report belongs to a year that is no longer the active one. Re-resolving its header
        // through the active year would silently move last year's accounting into this year.
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var oldYearId = Guid.NewGuid();
        var oldCategoryId = Guid.NewGuid();
        const int oldAccountNumber = 62900102;
        _budgetService.GetCategoryByIdAsync(oldCategoryId, Arg.Any<CancellationToken>())
            .Returns(MakeCategorySnapshot(oldCategoryId, null, "Last Year Category", null, oldYearId));
        StubExpenseAccounts((oldCategoryId, oldAccountNumber, "acc-old"));
        await SeedReportWithStatusAsync(reportId, member, oldCategoryId, oldYearId,
            ExpenseReportStatus.Submitted);

        await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(reportId, oldAccountNumber, "corrected");

        var loaded = await _sut.GetAsync(reportId);
        loaded!.Note.Should().Be("corrected");
        loaded.BudgetYearId.Should().Be(oldYearId);
        loaded.BudgetCategoryId.Should().Be(oldCategoryId);
    }

    [HumansFact]
    public async Task UpdateDraftAsync_OtherYearCategory_IsRejected()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var oldYearId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, member, Guid.NewGuid(), oldYearId,
            ExpenseReportStatus.Submitted);

        // The category account maps to the active year, not to this report's year.
        var result = await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(reportId, CategoryAccountNumber, "reclassified");

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_CategoryDifferentBudgetYear");
        var loaded = await _sut.GetAsync(reportId);
        loaded!.BudgetYearId.Should().Be(oldYearId);
    }

    [HumansFact]
    public async Task UpdateDraftAsync_OnADraft_StillStampsTheActiveYear()
    {
        // Pre-existing behaviour, deliberately unchanged: a draft is not booked anywhere yet.
        var (year, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Draft);

        await _sut.As(Caller, submitter).UpdateHeaderAsync(reportId, CategoryAccountNumber, "note");

        var loaded = await _sut.GetAsync(reportId);
        loaded!.BudgetYearId.Should().Be(year.Id);
    }

    [HumansFact]
    public async Task OnBehalfEdit_Each_AuditNamesMember()
    {
        // An admin changing somebody else's report is an action taken on their behalf, so each
        // header and line change owes them a trail — not just the create and the submit.
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        SetupUser(member, "Dani Member", "ES9121000418450200051332");
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;

        await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(id, CategoryAccountNumber, "corrected");
        var lineId = (await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Supplies", 25m)).LineId!.Value;
        await _sut.As(Caller, AsFinance(admin)).UpdateLineAsync(id, lineId, "Supplies (corrected)", 30m);
        await _sut.As(Caller, AsFinance(admin)).RemoveLineAsync(id, lineId);

        await _auditLog.Received(4).LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf,
            ExpensesAuditSubjectTypes.Report, id,
            Arg.Is<string>(d => d.Contains("Dani Member")),
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansTheory]
    [InlineData("Updated header")]
    [InlineData("Added line")]
    [InlineData("Updated line")]
    [InlineData("Removed line")]
    public async Task OnBehalfEditAudit_SaysWhatChanged(string expectedOpener)
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        SetupUser(member, "Dani Member", "ES9121000418450200051332");
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;

        await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(id, CategoryAccountNumber, "corrected");
        var lineId = (await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Supplies", 25m)).LineId!.Value;
        await _sut.As(Caller, AsFinance(admin)).UpdateLineAsync(id, lineId, "Supplies (corrected)", 30m);
        await _sut.As(Caller, AsFinance(admin)).RemoveLineAsync(id, lineId);

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf,
            ExpensesAuditSubjectTypes.Report, id,
            Arg.Is<string>(d => d.StartsWith(expectedOpener)),
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task EditingYourOwnReport_WritesNoOnBehalfAudit()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;

        await _sut.As(Caller, submitter).UpdateHeaderAsync(id, CategoryAccountNumber, "my note");
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Supplies", 25m)).LineId!.Value;
        await _sut.As(Caller, submitter).UpdateLineAsync(id, lineId, "Supplies", 30m);
        await _sut.As(Caller, submitter).RemoveLineAsync(id, lineId);

        await _auditLog.DidNotReceive().LogAsync(
            ExpensesAuditActions.ExpenseEditedOnBehalf,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AddLineAsync_FinanceAdminOnBehalf_Succeeds()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, member).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var lineId = (await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Supplies", 25m)).LineId!.Value;

        var loaded = await _sut.GetAsync(id);
        loaded!.Lines.Should().ContainSingle(l => l.Id == lineId);
        loaded.Total.Should().Be(25m);
    }



    [HumansFact]
    public async Task SubmitAsync_OnBehalf_SnapshotsMembersProfile()
    {
        // The payee is whoever the report belongs to. Reading the acting admin's profile here
        // would pay the admin's account for the member's receipts.
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, admin).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var lineId = (await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Item", 100m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(admin));

        SetupUser(member, "Dani Member", "ES9121000418450200051332");
        SetupUser(admin, "Ada Admin", "ES7100302053091234567895");

        var ok = (await _sut.As(Caller, admin).SubmitAsync(id)).Succeeded;

        ok.Should().BeTrue();
        var loaded = await _sut.GetAsync(id);
        loaded!.PayeeName.Should().Be("Dani Member");
        loaded.PayeeIban.Should().Be("ES9121000418450200051332");

        // Entity is the report and the actor is the admin, so the related id is the only thing
        // carrying the submission into Dani's own GDPR slice.
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseSubmit,
            "ExpenseReport", id,
            Arg.Any<string>(),
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task SaveSubmitterIbanAsync_OnBehalf_AuditsUnmaskedIban()
    {
        // memory/code/audit-pii-subject-allowed.md: the entry's subject is the member, so the
        // account number belongs in it — tracing a wrongly-typed IBAN needs the value typed.
        var (_, category) = SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, member, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Draft);
        SetupUser(member, "Dani Member", "ES9121000418450200051332");
        _financeWrite
            .SetIbanAsync(member, "ES9121000418450200051332", Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await _sut.As(Caller, admin).SaveSubmitterIbanAsync(reportId, "ES91 2100 0418 4502 0005 1332");

        result.Succeeded.Should().BeTrue();
        // The entry's entity type is Profile and its actor is the admin, so relatedEntityId is the
        // only thing tying the row carrying Dani's raw IBAN to Dani's own GDPR export.
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.IbanSet,
            ExpensesAuditSubjectTypes.Profile,
            member,
            "IBAN set for Dani Member to ES9121000418450200051332",
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task AttachFileToLineAsync_OnBehalf_AuditNamesMember()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var id = (await _sut.As(Caller, admin).CreateDraftAsync(member, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, AsFinance(admin)).AddLineAsync(id, "Item", 10m)).LineId!.Value;

        await using var stream = new MemoryStream([1, 2, 3]);
        await _sut.As(Caller, AsFinance(admin)).AttachFileToLineAsync(id, lineId, "receipt.pdf", "application/pdf", stream);

        // Entity is the report and the actor is the admin, so without the related id the upload
        // never reaches the member's own GDPR slice.
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseAttachmentUploaded,
            "ExpenseReport", id,
            Arg.Any<string>(),
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task SaveSubmitterIbanAsync_SubmittedReport_RefreshesPayeeSnapshot()
    {
        var (_, category) = SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, member, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted, payeeIban: "ES1000750000010000000000");
        SetupUser(member, "Dani Member", "ES9121000418450200051332");
        _financeWrite
            .SetIbanAsync(member, "ES9121000418450200051332", Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await _sut.As(Caller, admin).SaveSubmitterIbanAsync(
            reportId, "ES91 2100 0418 4502 0005 1332");

        result.Succeeded.Should().BeTrue();
        var loaded = await _sut.GetAsync(reportId);
        loaded!.PayeeIban.Should().Be("ES9121000418450200051332");
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpensePayeeIbanUpdated,
            "ExpenseReport", reportId,
            "Payee IBAN updated for Dani Member to ES9121000418450200051332.",
            admin,
            member,
            AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task SaveSubmitterIbanAsync_Draft_KeepsPayeeSnapshot()
    {
        var (_, category) = SetupActiveYear();
        var member = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, member, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Draft);
        _financeWrite
            .SetIbanAsync(member, "ES9121000418450200051332", Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await _sut.As(Caller, member).SaveSubmitterIbanAsync(
            reportId, "ES91 2100 0418 4502 0005 1332");

        result.Succeeded.Should().BeTrue();
        // Submit takes the snapshot; a draft has none to correct.
        (await _sut.GetAsync(reportId))!.PayeeIban.Should().BeEmpty();
        await _auditLog.DidNotReceive().LogAsync(
            ExpensesAuditActions.ExpensePayeeIbanUpdated,
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
            Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SaveSubmitterIbanAsync_ApprovedReport_KeepsPayeeSnapshot()
    {
        var (_, category) = SetupActiveYear();
        var member = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, member, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Approved, payeeIban: "ES1000750000010000000000");
        _financeWrite
            .SetIbanAsync(member, "ES9121000418450200051332", Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await _sut.As(Caller, member).SaveSubmitterIbanAsync(
            reportId, "ES91 2100 0418 4502 0005 1332");

        result.Succeeded.Should().BeTrue();
        // Already booked into Holded — the snapshot is history, not a live payment detail.
        (await _sut.GetAsync(reportId))!
            .PayeeIban.Should().Be("ES1000750000010000000000");
    }

    [HumansFact]
    public async Task SaveSubmitterIbanAsync_RefusesTheRemoval_OnASubmittedReport()
    {
        var (_, category) = SetupActiveYear();
        var member = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, member, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted, payeeIban: "ES1000750000010000000000");

        var result = await _sut.As(Caller, member).SaveSubmitterIbanAsync(
            reportId, null);

        result.Succeeded.Should().BeFalse();
        result.IsValidationError.Should().BeTrue();
        result.MessageKey.Should().Be("Expenses_Iban_RequiredForPendingReport");
        // Neither half of the change lands — profile and snapshot stay in agreement.
        await _financeWrite.DidNotReceive().SetIbanAsync(
            Arg.Any<Guid>(), null, Arg.Any<CancellationToken>());
        (await _sut.GetAsync(reportId))!
            .PayeeIban.Should().Be("ES1000750000010000000000");
    }

    [HumansFact]
    public async Task CoordinatorEndorseAsync_FlipsToCoordinatorEndorsed()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);

        var ok = (await _review.As(Caller, coordinator).CoordinatorEndorseAsync(reportId, null)).Succeeded;
        ok.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.CoordinatorEndorsed);
        loaded.CoordinatorEndorsedByUserId.Should().Be(coordinator);
    }


    [HumansFact]
    public async Task CoordinatorEndorseAsync_FinanceAdmin_Endorses()
    {
        var (_, category) = SetupActiveYear();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        var financeAdmin = Guid.NewGuid();
        _permissions.HoldsAsync(financeAdmin, ExpensesPermissions.Endorse, new Owner(TeamOwner.Kind, category.TeamId!.Value), Arg.Any<CancellationToken>()).Returns(false);

        var ok = (await _review.As(Caller, financeAdmin).CoordinatorEndorseAsync(reportId, null, auditReviewerLabel: "Finance admin")).Succeeded;

        ok.Should().BeTrue();
        (await _sut.GetAsync(reportId))!
            .Status.Should().Be(ExpenseReportStatus.CoordinatorEndorsed);
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseEndorse, "ExpenseReport", reportId,
            Arg.Is<string>(d => d.StartsWith("Finance admin endorsed")), financeAdmin);
    }

    [HumansFact]
    public async Task CoordinatorRejectAsync_FinanceAdmin_ReturnsToDraft()
    {
        var (_, category) = SetupActiveYear();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        var financeAdmin = Guid.NewGuid();
        _permissions.HoldsAsync(financeAdmin, ExpensesPermissions.Endorse, new Owner(TeamOwner.Kind, category.TeamId!.Value), Arg.Any<CancellationToken>()).Returns(false);

        var ok = (await _review.As(Caller, financeAdmin).CoordinatorRejectAsync(reportId, "Missing invoice", auditReviewerLabel: "Finance admin")).Succeeded;

        ok.Should().BeTrue();
        (await _sut.GetAsync(reportId))!
            .Status.Should().Be(ExpenseReportStatus.Draft);
    }

    [HumansFact]
    public async Task CoordinatorEndorseAsync_WritesAudit()
    {
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);

        (await _review.As(Caller, coordinator).CoordinatorEndorseAsync(reportId, null)).Succeeded.Should().BeTrue();

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseEndorse,
            "ExpenseReport", reportId,
            Arg.Any<string>(),
            coordinator);
    }

    [HumansFact]
    public async Task CoordinatorEndorseAsync_ReturnsSuccess_WhenEndorsed()
    {
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);

        var result = await _review.As(Caller, coordinator).CoordinatorEndorseAsync(reportId, null);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.CoordinatorEndorsed);
    }

    [HumansFact]
    public async Task CoordinatorRejectAsync_Coordinator_ReturnsToDraftWithAudit()
    {
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);

        var ok = (await _review.As(Caller, coordinator).CoordinatorRejectAsync(reportId, "Missing invoice")).Succeeded;
        ok.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Draft);
        loaded.LastRejectionReason.Should().Be("Missing invoice");

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseCoordinatorReject,
            "ExpenseReport", reportId,
            Arg.Any<string>(),
            coordinator);
    }

    [HumansFact]
    public async Task CoordinatorRejectAsync_ReturnsSuccess_WhenRejected()
    {
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);

        var result = await _review.As(Caller, coordinator).CoordinatorRejectAsync(reportId, "Missing invoice");

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Draft);
    }

    [HumansFact]
    public async Task CoordinatorEndorseAsync_PersistsTheAuthorizedMaximum()
    {
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);

        (await _review.As(Caller, coordinator).CoordinatorEndorseAsync(reportId, 40m)).Succeeded.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.MaxAmount.Should().Be(40m);
    }

    [HumansFact]
    public async Task ApproveAsync_MaxAmountOverridesTheCoordinatorsCap()
    {
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);
        (await _review.As(Caller, coordinator).CoordinatorEndorseAsync(reportId, 40m)).Succeeded.Should().BeTrue();

        (await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, 25m)).Succeeded.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.MaxAmount.Should().Be(25m);
    }

    [HumansFact]
    public async Task ApproveAsync_WithABlankMaxAmount_ClearsTheCoordinatorsCap()
    {
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);
        (await _review.As(Caller, coordinator).CoordinatorEndorseAsync(reportId, 40m)).Succeeded.Should().BeTrue();

        (await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, null)).Succeeded.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.MaxAmount.Should().BeNull();
    }

    [HumansFact]
    public async Task ApproveAsync_Pending_ApprovesWithAudit()
    {
        var (_, category) = SetupActiveYear();
        var actor = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        var ok = (await _review.As(Caller, actor).ApproveAsync(reportId, null, null)).Succeeded;
        ok.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Approved);
        loaded.ApprovedByUserId.Should().Be(actor);
        loaded.ApprovedAt.Should().Be(FakeNow);

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseApprove,
            "ExpenseReport", reportId,
            Arg.Any<string>(),
            actor);
    }

    [HumansTheory]
    [InlineData("es", "es")]
    [InlineData("", "en")]
    [InlineData(" ", "en")]
    [InlineData("not-a-culture", "en")]
    [InlineData("pt", "en")]
    public async Task ApproveAsync_Capped_EmailsCappedAmountMaskedIban(string language, string expectedCulture)
    {
        string amount;
        using (new CultureScope(expectedCulture))
            amount = 25m.ToEuro();
        using var actorCulture = new CultureScope("fr");
        // The one moment a member hears that money is coming.
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted, payeeIban: "ES9121000418450200051332", total: 40m);
        StubSubmitter(submitter, "Ana", "ana@example.com", language);

        var ok = (await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, 25m)).Succeeded;
        ok.Should().BeTrue();

        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "expense_approved"
                && m.RecipientEmail == "ana@example.com"
                && m.RecipientName == "Ana"
                && m.Subject.EndsWith("#" + expectedCulture, StringComparison.Ordinal)
                && m.HtmlBody.Contains(amount, StringComparison.Ordinal)
                && m.HtmlBody.Contains("ES91****332")
                && !m.HtmlBody.Contains("ES9121000418450200051332")
                && m.HtmlBody.Contains($"{TestExpensesEmails.BaseUrl}/Expenses/{reportId}")),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ApproveAsync_NoNotificationAddress_ApprovesWithoutEmail()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        StubSubmitter(submitter, "Ana", null, "es");

        var ok = (await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, null)).Succeeded;

        ok.Should().BeTrue();
        (await _sut.GetAsync(reportId))!
            .Status.Should().Be(ExpenseReportStatus.Approved);
        await _emailService.DidNotReceive().SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("audit")]
    [InlineData("callback")]
    [InlineData("verification")]
    [InlineData("notice-cancel")]
    public async Task ApprovalFailureBoundary_AttemptsNoticeOnlyForConfirmedCommits(string failureStage)
    {
        var (_, category) = SetupActiveYear();
        var reportId = Guid.NewGuid();
        var submitter = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var failure = new IOException("Approval follow-up failed");
        if (string.Equals(failureStage, "callback", StringComparison.Ordinal))
        {
            var grant = MakeGrant(status: GrantStatus.Claimed);
            await SeedGrantReportAsync(reportId, submitter, grant.Id, ExpenseReportStatus.Submitted);
            PutGrant(grant);
            _preapprovalWrites.ConsumeAsync(grant.Id, reportId, actor, Arg.Any<CancellationToken>(),
                Arg.Any<Action<Func<CancellationToken, Task>>>()).Returns(call =>
                {
                    call.ArgAt<Action<Func<CancellationToken, Task>>>(4)(_ => Task.FromException(failure));
                    return new PreapprovalWriteResult();
                });
        }
        else
            await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(), ExpenseReportStatus.Submitted);
        StubSubmitter(submitter, "Ana", "ana@example.com", "es");
        var attempts = 0;
        _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            attempts++;
            return string.Equals(failureStage, "notice-cancel", StringComparison.Ordinal)
                ? Task.FromException(new OperationCanceledException("Provider cancelled")) : Task.CompletedTask;
        });
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions);
        if (failureStage is "before" or "after" or "verification")
            options.AddInterceptors(new FailRemovalSave(failure, string.Equals(failureStage, "before", StringComparison.Ordinal)));
        var inner = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(options.Options));
        var repository = Substitute.For<IExpenseRepository>();
        repository.GetByIdAsync(reportId, Arg.Any<CancellationToken>()).Returns(call => inner.GetByIdAsync(reportId, call.Arg<CancellationToken>()));
        repository.ApproveAsync(reportId, actor, Arg.Any<ExpenseBooking?>(), Arg.Any<decimal?>(), Arg.Any<Instant>(),
            Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call => inner.ApproveAsync(reportId, actor,
                call.ArgAt<ExpenseBooking?>(2), call.ArgAt<decimal?>(3), call.ArgAt<Instant>(4), call.ArgAt<Guid>(5), call.Arg<CancellationToken>()));
        repository.GetLatestOutboxForReportAsync(reportId, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            return string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<HoldedExpenseOutboxEvent?>(new IOException("Verification unavailable"))
                : inner.GetLatestOutboxForReportAsync(reportId, call.Arg<CancellationToken>());
        });
        if (string.Equals(failureStage, "audit", StringComparison.Ordinal))
            _auditLog.LogAsync(ExpensesAuditActions.ExpenseApprove, ExpensesAuditSubjectTypes.Report, reportId, Arg.Any<string>(), actor)
                .Returns(Task.FromException(failure));
        var service = new ExpenseReportService(repository, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        var serviceReview = new ExpenseReviewService(repository, service, _expenseCaller, _budgetService, PermissionService(), _userService, _roles, _emailService, TestExpensesEmails.Create(), _auditLog, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReviewService>.Instance);

        var result = await serviceReview.As(Caller, actor).ApproveAsync(reportId, null, null);

        result.Succeeded.Should().Be(string.Equals(failureStage, "notice-cancel", StringComparison.Ordinal));
        attempts.Should().Be(failureStage is "before" or "verification" ? 0 : 1);
        await using var verify = new ExpensesDbContext(_expensesOptions);
        (await verify.ExpenseReports.SingleAsync()).Status.Should().Be(
            string.Equals(failureStage, "before", StringComparison.Ordinal) ? ExpenseReportStatus.Submitted : ExpenseReportStatus.Approved);
    }

    [HumansFact]
    public async Task ApproveAsync_WhenTheApprovalEmailFails_StillReportsSuccess()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        StubSubmitter(submitter, "Ana", "ana@example.com", "es");
        _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("smtp down"));

        var result = await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, null);

        result.Succeeded.Should().BeTrue();
        (await _sut.GetAsync(reportId))!
            .Status.Should().Be(ExpenseReportStatus.Approved);
    }

    [HumansFact]
    public async Task ApproveAsync_OnAReportThatCannotBeApproved_SendsNothing()
    {
        var (_, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Draft);
        StubSubmitter(submitter, "Ana", "ana@example.com", "es");

        var act = () => _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, null);

        await act.Should().ThrowAsync<AccessDeniedException>();
        await _emailService.DidNotReceive().SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ApproveAsync_PlainMember_IsDenied()
    {
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        var (_, category) = SetupActiveYear();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(), ExpenseReportStatus.Submitted);

        var act = () => _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, null);

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await _expenseRepo.GetByIdAsync(reportId))!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateDraftAsync_ForSomeoneElse_DeniesNonFinanceCaller(bool signedIn)
    {
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        SetupActiveYear();

        var act = () => _sut.As(Caller, signedIn ? Guid.NewGuid() : null)
            .CreateDraftAsync(Guid.NewGuid(), CategoryAccountNumber, "Draft");

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task CoordinatorEndorseAsync_SystemCaller_IsDenied()
    {
        var (_, category) = SetupActiveYear();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(), ExpenseReportStatus.Submitted);

        var act = () => _review.AsSystem(Caller).CoordinatorEndorseAsync(reportId, null);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    private void StubSubmitter(Guid userId, string burnerName, string? email, string language)
    {
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(
                user: new User { Id = userId, DisplayName = burnerName, BurnerName = burnerName, Email = email, PreferredLanguage = language, CreatedAt = FakeNow },
                userEmails: [], externalLogins: [],
                profile: null));
    }

    [HumansFact]
    public async Task ApproveAsync_OverrideAccount_AuditsBothThenRebooks()
    {
        var (_, category) = SetupActiveYear();
        var actor = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        (await _review.As(Caller, actor).ApproveAsync(reportId, OtherAccountNumber, null)).Succeeded.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.HoldedAccountNumber.Should().Be(OtherAccountNumber);
        loaded.HoldedAccountId.Should().Be(OtherAccountId);
        loaded.BudgetCategoryId.Should().BeNull();
        loaded.BudgetYearId.Should().BeNull();

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseApprove,
            "ExpenseReport", reportId,
            Arg.Any<string>(), actor);
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseCategoryOverride,
            "ExpenseReport", reportId,
            Arg.Any<string>(), actor);
    }

    [HumansFact]
    public async Task ApproveAsync_WithOverrideAccount_RefusesACategoryFromAnotherYear()
    {
        SetupActiveYear();
        var actor = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var oldYearId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), Guid.NewGuid(), oldYearId,
            ExpenseReportStatus.Submitted);

        var result = await _review.As(Caller, actor).ApproveAsync(reportId, CategoryAccountNumber, null);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_CategoryDifferentBudgetYear");
        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Submitted);
        loaded.BudgetYearId.Should().Be(oldYearId);
        await _auditLog.DidNotReceive().LogAsync(
            ExpensesAuditActions.ExpenseCategoryOverride, Arg.Any<string>(), reportId, Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task ApproveAsync_WithTheSameAccount_DoesNotAuditAnOverride()
    {
        var (_, category) = SetupActiveYear();
        var actor = Guid.NewGuid();
        var submitter = Guid.NewGuid();
        var reportId = (await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X")).ReportId!.Value;
        await using (var ctx = new ExpensesDbContext(_expensesOptions))
        {
            var tracked = await ctx.ExpenseReports.SingleAsync(r => r.Id == reportId);
            tracked.Status = ExpenseReportStatus.Submitted;
            await ctx.SaveChangesAsync();
        }

        (await _review.As(Caller, actor).ApproveAsync(reportId, CategoryAccountNumber, null)).Succeeded.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.BudgetCategoryId.Should().Be(category.Id);
        await _auditLog.DidNotReceive().LogAsync(
            ExpensesAuditActions.ExpenseCategoryOverride, Arg.Any<string>(), reportId, Arg.Any<string>(), Arg.Any<Guid>());
    }

    [HumansFact]
    public async Task ApproveAsync_ReturnsSuccess_WhenApproved()
    {
        var (_, category) = SetupActiveYear();
        var actor = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        var result = await _review.As(Caller, actor).ApproveAsync(reportId, null, null);

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Approved);
    }

    [HumansFact]
    public async Task ApproveAsync_ReturnsFailure_WhenReportMissing()
    {
        var result = await _review.As(Caller, Guid.NewGuid()).ApproveAsync(Guid.NewGuid(), null, null);

        result.Succeeded.Should().BeFalse();
        result.Error!.OperatorMessage.Should().Contain("Could not approve");
    }

    [HumansFact]
    public async Task FinanceRejectAsync_LeavesTheAuthorizedMaximumStanding()
    {
        // A rejection is not a decision about the cap: it stands until the next decider's form.
        var (_, category) = SetupActiveYear();
        var coordinator = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, coordinator);
        (await _review.As(Caller, coordinator).CoordinatorEndorseAsync(reportId, 40m)).Succeeded.Should().BeTrue();

        var ok = (await _review.As(Caller, Guid.NewGuid()).FinanceRejectAsync(reportId, "Wrong category")).Succeeded;

        ok.Should().BeTrue();
        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Draft);
        loaded.MaxAmount.Should().Be(40m);
    }

    [HumansFact]
    public async Task FinanceRejectAsync_Report_ReturnsToDraftWithAudit()
    {
        var (_, category) = SetupActiveYear();
        var actor = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        var ok = (await _review.As(Caller, actor).FinanceRejectAsync(reportId, "Wrong category")).Succeeded;
        ok.Should().BeTrue();

        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Draft);
        loaded.LastRejectionReason.Should().Be("Wrong category");

        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseReject,
            "ExpenseReport", reportId,
            Arg.Any<string>(), actor);
    }

    [HumansFact]
    public async Task FinanceRejectAsync_ReturnsSuccess_WhenRejected()
    {
        var (_, category) = SetupActiveYear();
        var actor = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, Guid.NewGuid(), category.Id, Guid.NewGuid(),
            ExpenseReportStatus.Submitted);

        var result = await _review.As(Caller, actor).FinanceRejectAsync(reportId, "Wrong category");

        result.Succeeded.Should().BeTrue();
        result.Error.Should().BeNull();
        var loaded = await _sut.GetAsync(reportId);
        loaded!.Status.Should().Be(ExpenseReportStatus.Draft);
    }

    [HumansFact]
    public async Task FinanceRejectAsync_ReturnsFailure_WhenReportMissing()
    {
        var result = await _review.As(Caller, Guid.NewGuid()).FinanceRejectAsync(Guid.NewGuid(), "Wrong category");

        result.Succeeded.Should().BeFalse();
        result.Error!.OperatorMessage.Should().Contain("Could not reject");
    }

    [HumansFact]
    public async Task GetReviewQueueAsync_ReturnsNonDraftNonWithdrawnCandidates()
    {
        var (_, category) = SetupActiveYear();
        var yearId = Guid.NewGuid();
        await SeedReportWithStatusAsync(Guid.NewGuid(), Guid.NewGuid(), category.Id, yearId, ExpenseReportStatus.Draft);
        await SeedReportWithStatusAsync(Guid.NewGuid(), Guid.NewGuid(), category.Id, yearId, ExpenseReportStatus.Submitted);
        await SeedReportWithStatusAsync(Guid.NewGuid(), Guid.NewGuid(), category.Id, yearId, ExpenseReportStatus.Approved);
        await SeedReportWithStatusAsync(Guid.NewGuid(), Guid.NewGuid(), category.Id, yearId, ExpenseReportStatus.Withdrawn);

        var queue = await _sut.GetReviewQueueAsync();
        queue.Should().HaveCount(2);
        queue.Should().OnlyContain(r =>
            r.Status != ExpenseReportStatus.Draft && r.Status != ExpenseReportStatus.Withdrawn);
    }



    [HumansFact]
    public async Task GetCoordinatorQueueAsync_ReturnsEmptyWhenNoTeams()
    {
        SetupActiveYear();

        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = userId }, [], [], null));
        var result = await _review.As(Caller, userId).GetCoordinatorQueueAsync();
        result.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetCoordinatorQueueAsync_ReturnsSubmittedReportsForCoordinatedCategories()
    {
        var (_, category) = SetupActiveYear();
        var coordinatorUserId = Guid.NewGuid();
        _userService.GetUserInfoAsync(coordinatorUserId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = coordinatorUserId }, [], [], null));
        var teamId = category.TeamId!.Value;
        var yearId = Guid.NewGuid();

        var submittedId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        await SeedReportWithStatusAsync(submittedId, Guid.NewGuid(), category.Id, yearId,
            ExpenseReportStatus.Submitted);
        await SeedReportWithStatusAsync(draftId, Guid.NewGuid(), category.Id, yearId,
            ExpenseReportStatus.Draft);

        // Also seed a Submitted report in a category the user does NOT coordinate.
        var otherCategoryId = Guid.NewGuid();
        var otherSubmittedId = Guid.NewGuid();
        await SeedReportWithStatusAsync(otherSubmittedId, Guid.NewGuid(), otherCategoryId, yearId,
            ExpenseReportStatus.Submitted);

        _permissions.HoldsAsync(coordinatorUserId, ExpensesPermissions.Endorse, new Owner(TeamOwner.Kind, teamId), Arg.Any<CancellationToken>()).Returns(true);

        var result = await _review.As(Caller, coordinatorUserId).GetCoordinatorQueueAsync();

        result.Should().HaveCount(1);
        result[0].Id.Should().Be(submittedId);
    }

    [HumansFact]
    public async Task GetHoldedTimelineAsync_Report_HasOwedWithOther()
    {
        var userId = Guid.NewGuid();
        SetupActiveYear();
        SetupUser(userId, "Alice Tester", "ES9121000418450200051332");
        var reportId = await SeedApprovedReportWithAttachmentAsync(userId);
        await _expenseRepo.SetHoldedContactLinkAsync(reportId, "c1", 40000007, FakeNow);
        var seededLineId = (await _sut.GetAsync(reportId))!.Lines[0].Id;
        await _expenseRepo.SetLineHoldedDocIdAsync(seededLineId, "doc-1", FakeNow);

        _finance.GetCreditorStatusAsync(40000007, Arg.Any<CancellationToken>())
            .Returns(new CreditorStatus(Balance: -200m, OwedToMember: 200m,
                LastPaymentDate: null, TotalPaid: 0m));

        var report = await _sut.GetAsync(reportId);
        var timeline = await _sut.GetHoldedTimelineAsync(report!.Id);

        timeline.Should().NotBeNull();
        timeline.RegisteredInHolded.Should().BeTrue();
        timeline.OwedToMember.Should().Be(200m);
        timeline.OtherAmount.Should().Be(200m - report!.Total);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetHoldedTimelineAsync_RegisteredTotal_UsesPayable(bool withdrawn)
    {
        // The seeded report has a 50 € line capped at 30 €, so a 30 € creditor balance is fully
        // explained by this report — counting the receipts total would leave 20 € as "other".
        var userId = Guid.NewGuid();
        SetupActiveYear();
        SetupUser(userId, "Alice Tester", "ES9121000418450200051332");
        var reportId = await SeedApprovedReportWithAttachmentAsync(userId, maxAmount: 30m);
        await _expenseRepo.SetHoldedContactLinkAsync(reportId, "c1", 40000007, FakeNow);
        var seededLineId = (await _sut.GetAsync(reportId))!.Lines[0].Id;
        await _expenseRepo.SetLineHoldedDocIdAsync(seededLineId, "doc-1", FakeNow);

        _finance.GetCreditorStatusAsync(40000007, Arg.Any<CancellationToken>())
            .Returns(new CreditorStatus(Balance: -30m, OwedToMember: 30m,
                LastPaymentDate: null, TotalPaid: 0m));

        if (withdrawn)
            await MarkWithdrawnAfterApprovalAsync(reportId);

        var report = await _sut.GetAsync(reportId);
        var timeline = await _sut.GetHoldedTimelineAsync(report!.Id);

        report!.Total.Should().Be(50m);
        timeline!.MemberRegisteredTotal.Should().Be(30m);
        timeline.OtherAmount.Should().Be(0m);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetHoldedTimelineAsync_RegisteredTotal_CountsLinesWithDoc(bool withdrawn)
    {
        // A per-line push that failed partway: line A's doc was created, line B's wasn't yet.
        // Only A's 40 € is booked in Holded, so the registered total must not claim B's 60 € too.
        var userId = Guid.NewGuid();
        SetupActiveYear();
        SetupUser(userId, "Alice Tester", "ES9121000418450200051332");

        var reportId = (await _sut.As(Caller, userId).CreateDraftAsync(userId, CategoryAccountNumber, "Project X")).ReportId!.Value;
        var lineAId = (await _sut.As(Caller, userId).AddLineAsync(reportId, "A", 40m)).LineId!.Value;
        var lineBId = (await _sut.As(Caller, userId).AddLineAsync(reportId, "B", 60m)).LineId!.Value;
        foreach (var lineId in new[] { lineAId, lineBId })
        {
            await using var stream = new MemoryStream([7, 8, 9]);
            await _sut.As(Caller, userId).AttachFileToLineAsync(
                reportId, lineId, "receipt.pdf", "application/pdf", stream);
        }
        ((await _sut.As(Caller, userId).SubmitAsync(reportId)).Succeeded).Should().BeTrue();
        ((await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, null)).Succeeded).Should().BeTrue();

        await _expenseRepo.SetHoldedContactLinkAsync(reportId, "c1", 40000007, FakeNow);
        await _expenseRepo.SetLineHoldedDocIdAsync(lineAId, "doc-a", FakeNow);

        _finance.GetCreditorStatusAsync(40000007, Arg.Any<CancellationToken>())
            .Returns(new CreditorStatus(Balance: -40m, OwedToMember: 40m,
                LastPaymentDate: null, TotalPaid: 0m));

        if (withdrawn)
            await MarkWithdrawnAfterApprovalAsync(reportId);

        var report = await _sut.GetAsync(reportId);
        var timeline = await _sut.GetHoldedTimelineAsync(report!.Id);

        timeline!.MemberRegisteredTotal.Should().Be(40m);
        timeline.OtherAmount.Should().Be(0m);
    }

    [HumansFact]
    public async Task GetHoldedTimelineAsync_Paid_HasTotalWithDate()
    {
        var userId = Guid.NewGuid();
        SetupActiveYear();
        SetupUser(userId, "Alice Tester", "ES9121000418450200051332");
        var reportId = await SeedApprovedReportWithAttachmentAsync(userId);
        await _expenseRepo.SetHoldedContactLinkAsync(reportId, "c1", 40000007, FakeNow);
        var seededLineId = (await _sut.GetAsync(reportId))!.Lines[0].Id;
        await _expenseRepo.SetLineHoldedDocIdAsync(seededLineId, "doc-1", FakeNow);

        _finance.GetCreditorStatusAsync(40000007, Arg.Any<CancellationToken>())
            .Returns(new CreditorStatus(Balance: -50m, OwedToMember: 50m,
                LastPaymentDate: new LocalDate(2026, 4, 20), TotalPaid: 50m));

        var report = await _sut.GetAsync(reportId);
        var timeline = await _sut.GetHoldedTimelineAsync(report!.Id);

        timeline!.TotalPaid.Should().Be(50m);
        timeline.PaidOn.Should().Be(new LocalDate(2026, 4, 20));
    }

    [HumansFact]
    public async Task AddMileageLineAsync_ValidTrip_ComputesAmount()
    {
        SetupActiveYear();
        var userId = Guid.NewGuid();
        var id = (await _sut.As(Caller, userId).CreateDraftAsync(userId, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.AddMileageLineAsync(id, "Berlin", "Barcelona", 1281m);

        result.Succeeded.Should().BeTrue();
        var line = (await _sut.GetAsync(id))!.Lines.Single();
        line.LineType.Should().Be(ExpenseLineType.Mileage);
        line.Amount.Should().Be(333.06m); // 1281 * 0.26
        line.Description.Should().Be("Berlin to Barcelona, 1281 km @ €0.26 = €333.06");
        line.AttachmentId.Should().BeNull();
    }

    [HumansFact]
    public async Task AddPerDiemLineAsync_Overnight_ComputesAmount()
    {
        SetupActiveYear();
        var userId = Guid.NewGuid();
        var id = (await _sut.As(Caller, userId).CreateDraftAsync(userId, CategoryAccountNumber, "Project X")).ReportId!.Value;

        var result = await _sut.AddPerDiemLineAsync(id, PerDiemKind.Overnight, 3, "Assembly Madrid");

        result.Succeeded.Should().BeTrue();
        var line = (await _sut.GetAsync(id))!.Lines.Single();
        line.LineType.Should().Be(ExpenseLineType.PerDiem);
        line.Amount.Should().Be(160.02m); // 3 * 53.34
        line.Description.Should().Be("Per diem: 3 days overnight @ €53.34 = €160.02 — Assembly Madrid");
        line.AttachmentId.Should().BeNull();
    }

    [HumansFact]
    public async Task AddPerDiemLineAsync_OneDay_UsesDayTripRate()
    {
        SetupActiveYear();
        var userId = Guid.NewGuid();
        var id = (await _sut.As(Caller, userId).CreateDraftAsync(userId, CategoryAccountNumber, "Project X")).ReportId!.Value;

        await _sut.AddPerDiemLineAsync(id, PerDiemKind.DayTrip, 1, null);

        var line = (await _sut.GetAsync(id))!.Lines.Single();
        line.Amount.Should().Be(26.67m);
        line.Description.Should().Be("Per diem: 1 day day-trip @ €26.67 = €26.67");
    }

    [HumansTheory]
    [InlineData(ExpenseReportStatus.Draft, false)]
    [InlineData(ExpenseReportStatus.Draft, true)]
    [InlineData(ExpenseReportStatus.Submitted, false)]
    [InlineData(ExpenseReportStatus.Submitted, true)]
    [InlineData(ExpenseReportStatus.CoordinatorEndorsed, false)]
    [InlineData(ExpenseReportStatus.CoordinatorEndorsed, true)]
    public async Task EditCommands_EnforceTheirOwnStatusWindows(ExpenseReportStatus status, bool correction)
    {
        static ExpenseMutationResult Added(ExpenseAddLineResult result) => new(result.Succeeded, result.Error);
        var owner = Guid.NewGuid();
        var actor = correction ? Guid.NewGuid() : owner;
        var expectedSuccess = status == ExpenseReportStatus.Draft
            || (correction && status is ExpenseReportStatus.Submitted or ExpenseReportStatus.CoordinatorEndorsed);
        foreach (var action in new[] { "Edit", "AddLine", "UpdateLine", "RemoveLine", "AttachFile", "RemoveAttachment" })
        {
            SetupActiveYear();
            var id = (await _sut.As(Caller, owner).CreateDraftAsync(owner, CategoryAccountNumber, "Original")).ReportId!.Value;
            var lineId = (await _sut.As(Caller, owner).AddLineAsync(id, "Item", 10m)).LineId!.Value;
            await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(owner));
            await using (var context = new ExpensesDbContext(_expensesOptions))
            {
                var stored = await context.ExpenseReports.SingleAsync(r => r.Id == id);
                stored.Status = status;
                await context.SaveChangesAsync();
            }
            var report = (await _sut.GetAsync(id))!;
            using var content = new MemoryStream([1, 2, 3]);
            var result = action switch
            {
                "Edit" => (correction
                    ? await _sut.As(Caller, AsFinance(actor)).UpdateHeaderAsync(id, report.HoldedAccountNumber, "Updated")
                    : await _sut.As(Caller, actor).UpdateHeaderAsync(id, report.HoldedAccountNumber, "Updated")),
                "AddLine" => Added(correction
                    ? await _sut.As(Caller, AsFinance(actor)).AddLineAsync(id, "Item", 20m)
                    : await _sut.As(Caller, actor).AddLineAsync(id, "Item", 20m)),
                "UpdateLine" => (correction
                    ? await _sut.As(Caller, AsFinance(actor)).UpdateLineAsync(id, lineId, "Updated", 20m)
                    : await _sut.As(Caller, actor).UpdateLineAsync(id, lineId, "Updated", 20m)),
                "RemoveLine" => (correction
                    ? await _sut.As(Caller, AsFinance(actor)).RemoveLineAsync(id, lineId)
                    : await _sut.As(Caller, actor).RemoveLineAsync(id, lineId)),
                "AttachFile" => (correction
                    ? await _sut.As(Caller, AsFinance(actor)).AttachFileToLineAsync(id, lineId, "receipt.pdf", "application/pdf", content)
                    : await _sut.As(Caller, actor).AttachFileToLineAsync(id, lineId, "receipt.pdf", "application/pdf", content)),
                "RemoveAttachment" => (correction
                    ? await _sut.As(Caller, AsFinance(actor)).RemoveAttachmentFromLineAsync(id, lineId)
                    : await _sut.As(Caller, actor).RemoveAttachmentFromLineAsync(id, lineId)),
                _ => throw new InvalidOperationException(action)
            };
            result.Succeeded.Should().Be(expectedSuccess, $"{action} enforces its {status} window");
            if (expectedSuccess)
                result.Error.Should().BeNull($"{action} accepts {status} for this command");
            else
            {
                result.Error!.ResourceKey.Should().Be("Expenses_Validation_ReportCannotBeEditedInStatus", $"{action} refuses {status}");
                var unchanged = (await _sut.GetAsync(id))!;
                unchanged.Total.Should().Be(report.Total);
                unchanged.Note.Should().Be(report.Note);
                unchanged.Lines.Should().ContainSingle(line => line.Id == lineId && line.AttachmentId != null);
            }
        }
    }

    private static readonly Guid DeclineFinanceAdmin = Guid.NewGuid();

    /// <summary>Seeds a report holding lines of the given amounts (the first <paramref name="declinedCount"/>
    /// already declined), with <c>Total</c> the accepted sum — the state the repository maintains.</summary>
    private async Task<(Guid ReportId, Guid CategoryId, Guid TeamId, Guid[] LineIds)> SeedDeclineReportAsync(
        ExpenseReportStatus status, Guid submitter, decimal? maxAmount, int declinedCount, params decimal[] amounts)
    {
        var (_, category) = SetupActiveYear();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, submitter, category.Id, Guid.NewGuid(), status);

        var lineIds = new List<Guid>();
        await using var ctx = new ExpensesDbContext(_expensesOptions);
        var report = await ctx.ExpenseReports.SingleAsync(r => r.Id == reportId);
        report.MaxAmount = maxAmount;
        for (var i = 0; i < amounts.Length; i++)
        {
            var declined = i < declinedCount;
            var id = Guid.NewGuid();
            lineIds.Add(id);
            ctx.ExpenseLines.Add(new ExpenseLine
            {
                Id = id,
                ExpenseReportId = reportId,
                Description = $"Line {i}",
                Amount = amounts[i],
                LineType = ExpenseLineType.Receipt,
                SortOrder = i,
                DeclinedAt = declined ? FakeNow : null,
                DeclinedReason = declined ? "Not eligible" : null,
                DeclinedByUserId = declined ? DeclineFinanceAdmin : null,
            });
            if (!declined) report.Total += amounts[i];
        }
        await ctx.SaveChangesAsync();
        return (reportId, category.Id, category.TeamId!.Value, [.. lineIds]);
    }

    [HumansTheory]
    [InlineData(ExpenseReportStatus.Submitted)]
    [InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    public async Task DeclineLine_Valid_DropsFromTotalKeepsLine(ExpenseReportStatus status)
    {
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            status, Guid.NewGuid(), null, 0, 100m, 50m);

        var result = await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lines[1], "  Alcohol is not reimbursable  ");

        result.Succeeded.Should().BeTrue();
        var loaded = (await _sut.GetAsync(reportId))!;
        loaded.Total.Should().Be(100m);
        loaded.Payable.Should().Be(100m);
        loaded.Lines.Should().HaveCount(2);
        var declined = loaded.Lines.Single(l => l.Id == lines[1]);
        declined.Declined.Should().BeTrue();
        declined.DeclinedReason.Should().Be("Alcohol is not reimbursable");
        declined.DeclinedByUserId.Should().Be(DeclineFinanceAdmin);
        declined.DeclinedAt.Should().Be(FakeNow);
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseLineDeclined, "ExpenseReport", reportId,
            Arg.Is<string>(d => d.Contains("Line 1") && d.Contains("Alcohol is not reimbursable")),
            DeclineFinanceAdmin);
    }

    [HumansFact]
    public async Task DeclineLine_Capped_PaysLesserOfTotalOrCap()
    {
        // €500 of receipts, a €400 cap, €50 declined: accepted total €450, payout still €400.
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Submitted, Guid.NewGuid(), 400m, 0, 450m, 50m);

        (await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lines[1], "Duplicate")).Succeeded.Should().BeTrue();

        var loaded = (await _sut.GetAsync(reportId))!;
        loaded.Total.Should().Be(450m);
        loaded.MaxAmount.Should().Be(400m);
        loaded.Payable.Should().Be(400m);
    }

    [HumansFact]
    public async Task DeclineLine_TotalDropsUnderCap_PaysAcceptedTotal()
    {
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Submitted, Guid.NewGuid(), 400m, 0, 300m, 100m, 50m);

        (await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lines[0], "Personal")).Succeeded.Should().BeTrue();

        var loaded = (await _sut.GetAsync(reportId))!;
        loaded.Total.Should().Be(150m);
        loaded.Payable.Should().Be(150m);
        loaded.MaxAmount.Should().Be(400m);
    }

    [HumansTheory]
    [InlineData(ExpenseReportStatus.Submitted)]
    [InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    public async Task UndoDeclineLine_Declined_RestoresLineToTotal(ExpenseReportStatus status)
    {
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            status, Guid.NewGuid(), null, 1, 50m, 100m);

        var result = await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).UndoDeclineLineAsync(reportId, lines[0]);

        result.Succeeded.Should().BeTrue();
        var loaded = (await _sut.GetAsync(reportId))!;
        loaded.Total.Should().Be(150m);
        loaded.Payable.Should().Be(150m);
        var line = loaded.Lines.Single(l => l.Id == lines[0]);
        line.Declined.Should().BeFalse();
        line.DeclinedReason.Should().BeNull();
        line.DeclinedByUserId.Should().BeNull();
        line.DeclinedAt.Should().BeNull();
        await _auditLog.Received(1).LogAsync(
            ExpensesAuditActions.ExpenseLineDeclineUndone, "ExpenseReport", reportId,
            Arg.Is<string>(d => d.Contains("Line 0")), DeclineFinanceAdmin);
    }

    [HumansFact]
    public async Task DeclineLine_CoordinatorWhileSubmitted_Works()
    {
        var coordinator = Guid.NewGuid();
        var (reportId, categoryId, teamId, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Submitted, Guid.NewGuid(), null, 0, 100m, 50m);
        SetupCoordinatorAuthz(categoryId, teamId, coordinator);

        var result = await _review.As(Caller, coordinator).DeclineLineAsync(reportId, lines[1], "Not for this budget");

        result.Succeeded.Should().BeTrue();
        (await _sut.GetAsync(reportId))!.Total.Should().Be(100m);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstReviewLineDecision_EndorsedReport_IsRefused(bool undo)
    {
        var coordinator = Guid.NewGuid();
        var (reportId, categoryId, teamId, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.CoordinatorEndorsed, Guid.NewGuid(), null, undo ? 1 : 0, 100m, 50m);
        SetupCoordinatorAuthz(categoryId, teamId, coordinator);

        var before = (await _expenseRepo.GetByIdAsync(reportId))!.Total;
        var result = undo
            ? await _review.As(Caller, coordinator).UndoDeclineLineAsync(reportId, lines[0])
            : await _review.As(Caller, coordinator).DeclineLineAsync(reportId, lines[1], "Too late");

        result.Succeeded.Should().BeFalse();
        (await _expenseRepo.GetByIdAsync(reportId))!.Total.Should().Be(before);
    }

    [HumansTheory]
    [InlineData(ExpenseReportStatus.Draft)]
    [InlineData(ExpenseReportStatus.Approved)]
    [InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task DeclineLine_OutsideDecisionWindow_IsRefused(ExpenseReportStatus status)
    {
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(status, Guid.NewGuid(), null, 0, 100m);

        var act = () => _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lines[0], "Too late");

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await _sut.GetAsync(reportId))!.Total.Should().Be(100m);
    }

    [HumansFact]
    public async Task DeclineLine_InvalidRequest_IsRefused()
    {
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Submitted, Guid.NewGuid(), null, 0, 100m, 50m);
        var proofId = Guid.NewGuid();
        await using (var ctx = new ExpensesDbContext(_expensesOptions))
        {
            ctx.ExpenseLines.Add(new ExpenseLine
            {
                Id = proofId,
                ExpenseReportId = reportId,
                Description = "Proof",
                Amount = 90m,
                LineType = ExpenseLineType.Receipt,
                ParentLineId = lines[0],
                SortOrder = 9,
            });
            await ctx.SaveChangesAsync();
        }

        (await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lines[1], "   "))
            .Succeeded.Should().BeFalse();
        (await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, proofId, "Proof"))
            .Succeeded.Should().BeFalse();

        (await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lines[1], "First"))
            .Succeeded.Should().BeTrue();
        (await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lines[1], "Second"))
            .Succeeded.Should().BeFalse();

        var loaded = (await _sut.GetAsync(reportId))!;
        loaded.Total.Should().Be(100m);
        loaded.Lines.Single(l => l.Id == lines[1]).DeclinedReason.Should().Be("First");
        loaded.Lines.Single(l => l.Id == proofId).Declined.Should().BeFalse();
    }

    [HumansFact]
    public async Task RemoveLine_Declined_TotalUnchanged()
    {
        var submitter = Guid.NewGuid();
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Draft, submitter, null, 1, 50m, 100m);

        var result = await _sut.As(Caller, submitter).RemoveLineAsync(
            reportId, lines[0]);

        result.Succeeded.Should().BeTrue();
        var loaded = (await _sut.GetAsync(reportId))!;
        loaded.Lines.Should().ContainSingle(l => l.Id == lines[1]);
        loaded.Total.Should().Be(100m);
    }

    [HumansFact]
    public async Task ReplaceFile_DeclinedLine_ClearsDecline()
    {
        var submitter = Guid.NewGuid();
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Draft, submitter, null, 1, 50m, 100m);

        ExpenseReportDto? atAudit = null;
        _auditLog.LogAsync(ExpensesAuditActions.ExpenseAttachmentUploaded,
                Arg.Any<string>(), reportId, Arg.Any<string>(), submitter, submitter, AuditSubjectTypes.User)
            .Returns(async _ => { atAudit = await _sut.GetAsync(reportId); });

        await using var stream = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            reportId, lines[0], "receipt.pdf", "application/pdf", stream);

        result.Succeeded.Should().BeTrue();
        var loaded = (await _sut.GetAsync(reportId))!;
        var line = loaded.Lines.Single(l => l.Id == lines[0]);
        line.Declined.Should().BeFalse();
        line.DeclinedReason.Should().BeNull();
        loaded.Total.Should().Be(150m);
        atAudit.Should().NotBeNull();
        atAudit!.Total.Should().Be(150m);
        atAudit.Lines.Single(l => l.Id == lines[0]).Declined.Should().BeFalse();
    }

    [HumansFact]
    public async Task ReplaceFile_ReacceptanceSaveFails_KeepsPreviousReceipt()
    {
        var submitter = Guid.NewGuid();
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Draft, submitter, null, 1, 50m, 100m);
        var previous = MakeAttachment(submitter);
        await _expenseRepo.ReplaceLineAttachmentAsync(reportId, lines[0], previous);
        var options = new DbContextOptionsBuilder<ExpensesDbContext>(_expensesOptions)
            .AddInterceptors(new FailReceiptReacceptance()).Options;
        var repo = new ExpenseRepository(new TestDbContextFactory<ExpensesDbContext>(options));
        var service = new ExpenseReportService(repo, _expenseCaller, _fileStorage, _budgetService, _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(), _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock, NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        string? newKey = null;
        _fileStorage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(call => { newKey = call.Arg<string>(); return Task.CompletedTask; });

        await using var stream = new MemoryStream([1, 2, 3]);
        var result = await service.As(Caller, submitter).AttachFileToLineAsync(reportId,
            lines[0], "replacement.pdf", "application/pdf", stream);

        result.Succeeded.Should().BeFalse();
        var loaded = (await service.GetAsync(reportId))!;
        var line = loaded.Lines.Single(l => l.Id == lines[0]);
        line.AttachmentId.Should().Be(previous.Id);
        line.DeclinedReason.Should().Be("Not eligible");
        line.DeclinedAt.Should().Be(FakeNow);
        loaded.Total.Should().Be(100m);
        await using var context = new ExpensesDbContext(_expensesOptions);
        (await context.ExpenseAttachments.ToListAsync()).Should().ContainSingle(a => a.Id == previous.Id);
        await _fileStorage.DidNotReceive().DeleteAsync(
            ExpenseReportService.AttachmentKey(previous.Id, previous.Extension), Arg.Any<CancellationToken>());
        await _fileStorage.Received(1).DeleteAsync(newKey!, CancellationToken.None);
        await _auditLog.DidNotReceive().LogAsync(ExpensesAuditActions.ExpenseAttachmentUploaded,
            Arg.Any<string>(), reportId, Arg.Any<string>(), submitter, submitter, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task ReplaceFile_UploadRollsBack_KeepsDecline()
    {
        var submitter = Guid.NewGuid();
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(
            ExpenseReportStatus.Draft, submitter, null, 1, 50m, 100m);
        _auditLog.LogAsync(
                ExpensesAuditActions.ExpenseAttachmentUploaded,
                Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid>(),
                Arg.Any<Guid?>(), Arg.Any<string?>())
            .ThrowsAsync(new IOException("audit unavailable"));

        await using var stream = new MemoryStream([1, 2, 3]);
        var result = await _sut.As(Caller, submitter).AttachFileToLineAsync(
            reportId, lines[0], "receipt.pdf", "application/pdf", stream);

        result.Succeeded.Should().BeFalse();
        var loaded = (await _sut.GetAsync(reportId))!;
        var line = loaded.Lines.Single(l => l.Id == lines[0]);
        line.Declined.Should().BeTrue();
        line.DeclinedReason.Should().Be("Not eligible");
        line.DeclinedByUserId.Should().Be(DeclineFinanceAdmin);
        line.DeclinedAt.Should().Be(FakeNow);
        loaded.Total.Should().Be(100m);
    }

    [HumansFact]
    public async Task HoldedPush_SendsAcceptedLinesOnly()
    {
        var (_, category) = SetupActiveYear();
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(userId, UserFixtures.Profile(), burnerName: "Meri", firstName: "Maria", lastName: "Garcia"));
        _finance.GetIbanAsync(userId, Arg.Any<CancellationToken>()).Returns("ES9121000418450200051332");
        _budgetService.GetCategoryByIdAsync(category.Id, Arg.Any<CancellationToken>()).Returns(
            MakeCategorySnapshot(category.Id, teamId: null, "Test Category"));
        _financeWrite.EnsureCreditorContactAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("contact-123");
        _holdedWrite.CreatePurchaseDocumentAsync(Arg.Any<HoldedPurchaseDocumentInput>(), Arg.Any<CancellationToken>())
            .Returns("doc-1");
        _holdedService.GetContactsAsync(Arg.Any<CancellationToken>())
            .Returns(new HoldedContactMirror(Instant.FromUtc(2026, 1, 1, 0, 0), [new HoldedContactDto { Id = "contact-123", SupplierAccountNum = 40000007 }]));
        _fileStorage.TryReadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new byte[] { 1, 2, 3 });

        var reportId = (await _sut.As(Caller, userId).CreateDraftAsync(userId, CategoryAccountNumber, "note")).ReportId!.Value;
        var lineIds = new List<Guid>();
        foreach (var (description, amount) in new[] { ("Wood", 50m), ("Nails", 20m) })
        {
            var lineId = (await _sut.As(Caller, userId).AddLineAsync(reportId, description, amount)).LineId!.Value;
            lineIds.Add(lineId);
            await using var stream = new MemoryStream([7, 8, 9]);
            (await _sut.As(Caller, userId).AttachFileToLineAsync(
                reportId, lineId, "receipt.pdf", "application/pdf", stream)).Succeeded.Should().BeTrue();
        }
        (await _sut.As(Caller, userId).SubmitAsync(reportId)).Succeeded.Should().BeTrue();
        (await _review.As(Caller, AsFinance(DeclineFinanceAdmin)).DeclineLineAsync(reportId, lineIds[1], "Personal")).Succeeded.Should().BeTrue();
        (await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, null)).Succeeded.Should().BeTrue();

        await _backgroundProcessor.DrainHoldedOutboxAsync(100);

        await _holdedWrite.Received(1).CreatePurchaseDocumentAsync(
            Arg.Any<HoldedPurchaseDocumentInput>(), Arg.Any<CancellationToken>());
        await _holdedWrite.Received(1).CreatePurchaseDocumentAsync(
            Arg.Is<HoldedPurchaseDocumentInput>(i =>
                string.Equals(i.Description, "ER: Wood", StringComparison.Ordinal)
                && i.Lines.Sum(l => l.Amount) == 50m),
            Arg.Any<CancellationToken>());
        var loaded = (await _sut.GetAsync(reportId))!;
        loaded.Lines.Single(l => l.Id == lineIds[0]).HoldedDocId.Should().Be("doc-1");
        loaded.Lines.Single(l => l.Id == lineIds[1]).HoldedDocId.Should().BeNull();
    }

    [HumansFact]
    public async Task DrainHoldedOutboxAsync_SecondReport_ReusesContactId()
    {
        // A member whose Holded contact predates holded_creditor_contacts has a contact id on older
        // reports and no binding row. Seeding only from the report being pushed sends Finance a null,
        // which POSTs a second contact and splits their payables — so seed from the earlier report.
        var (_, category) = SetupActiveYear();
        var userId = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(userId, UserFixtures.Profile(), burnerName: "Meri", firstName: "Maria", lastName: "Garcia"));
        _finance.GetIbanAsync(userId, Arg.Any<CancellationToken>()).Returns("ES9121000418450200051332");
        _budgetService.GetCategoryByIdAsync(category.Id, Arg.Any<CancellationToken>()).Returns(
            MakeCategorySnapshot(category.Id, teamId: null, "Test Category"));
        _financeWrite.EnsureCreditorContactAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("contact-123");
        _holdedWrite.CreatePurchaseDocumentAsync(Arg.Any<HoldedPurchaseDocumentInput>(), Arg.Any<CancellationToken>())
            .Returns("doc-1");
        _holdedService.GetContactsAsync(Arg.Any<CancellationToken>())
            .Returns(new HoldedContactMirror(Instant.FromUtc(2026, 1, 1, 0, 0), [new HoldedContactDto { Id = "contact-123", SupplierAccountNum = 40000007 }]));
        _fileStorage.TryReadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new byte[] { 1, 2, 3 });

        // First report links the member to contact-123 — this is the pre-existing Holded contact.
        await SeedApprovedReportWithAttachmentAsync(userId);
        await _backgroundProcessor.DrainHoldedOutboxAsync(100);
        _finance.ClearReceivedCalls();
        _financeWrite.ClearReceivedCalls();

        // A fresh report for the same member carries no contact id of its own.
        await SeedApprovedReportWithAttachmentAsync(userId);
        await _backgroundProcessor.DrainHoldedOutboxAsync(100);

        // The earlier report's contact id (and its account number) are passed as the seed,
        // so Finance reuses the existing contact instead of creating a duplicate.
        await _financeWrite.Received(1).EnsureCreditorContactAsync(
            userId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            "contact-123", 40000007, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task DrainHoldedOutboxAsync_NewContact_PersistsContactLink()
    {
        // A user with distinct legal name and burner.
        var (_, category) = SetupActiveYear();
        var userId = Guid.NewGuid();
        const string legalFirst = "Maria";
        const string legalLast = "Garcia";
        const string legalName = "Maria Garcia";
        const string burnerName = "Meri"; // deliberately different from legal name
        const string iban = "ES9121000418450200051332";

        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(userId, UserFixtures.Profile(), burnerName: burnerName, firstName: legalFirst, lastName: legalLast));
        _finance.GetIbanAsync(userId, Arg.Any<CancellationToken>()).Returns(iban);

        // Seed approved report with an attachment via the real service flow
        var reportId = await SeedApprovedReportWithAttachmentAsync(userId);

        // Reload so we can verify the line's attachment key for fileStorage
        var reportBefore = await _sut.GetAsync(reportId);
        var line = reportBefore!.Lines[0];

        // Contact enrichment is delegated to Finance.
        _financeWrite.EnsureCreditorContactAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("contact-123");
        _holdedWrite.CreatePurchaseDocumentAsync(Arg.Any<HoldedPurchaseDocumentInput>(), Arg.Any<CancellationToken>())
            .Returns("doc-1");
        _holdedService.GetContactsAsync(Arg.Any<CancellationToken>())
            .Returns(new HoldedContactMirror(Instant.FromUtc(2026, 1, 1, 0, 0), [new HoldedContactDto { Id = "contact-123", SupplierAccountNum = 40000007 }]));
        _fileStorage.TryReadAsync(
                ExpenseReportService.AttachmentKey(line.Attachment!.Id, line.Attachment.Extension),
                Arg.Any<CancellationToken>())
            .Returns(new byte[] { 1, 2, 3 });

        // Also set up category for DrainHoldedOutboxAsync (it re-fetches)
        _budgetService.GetCategoryByIdAsync(category.Id, Arg.Any<CancellationToken>()).Returns(
            MakeCategorySnapshot(category.Id, teamId: null, "Test Category"));

        await _backgroundProcessor.DrainHoldedOutboxAsync(100);

        // Contact enrichment is delegated to Finance with the legal name, burner and iban
        // (the contact payload itself — Name/TradeName — is covered in HoldedFinanceServiceTests).
        await _financeWrite.Received(1).EnsureCreditorContactAsync(
            userId, legalName, burnerName, iban,
            Arg.Any<string?>(), Arg.Any<int?>(), ExpenseReportBackgroundProcessor.OutboxJobName,
            Arg.Any<CancellationToken>());

        // The resolved 400000xx number is written back to the member's binding, under the
        // outbox job's name so Finance's audit entry names the actor
        await _financeWrite.Received(1).SetCreditorAccountNumAsync(
            userId, 40000007, ExpenseReportBackgroundProcessor.OutboxJobName, Arg.Any<CancellationToken>());

        // The contact link is mirrored onto the report.
        var loaded = await _sut.GetAsync(reportId);
        loaded!.HoldedContactId.Should().Be("contact-123");
        loaded.HoldedSupplierAccountNum.Should().Be(40000007);
    }

    /// <summary>
    /// Seeds a report all the way through Draft → line → attachment → Submit → Approve
    /// using the real sut + expenseRepo, so the outbox event row is written.
    /// </summary>
    private async Task<Guid> SeedApprovedReportWithAttachmentAsync(
        Guid submitterId, decimal? maxAmount = null)
    {
        var reportId = (await _sut.As(Caller, submitterId).CreateDraftAsync(submitterId, CategoryAccountNumber, "outbox test note")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, submitterId).AddLineAsync(reportId, "Test line", 50m)).LineId!.Value;

        await using var stream = new MemoryStream([7, 8, 9]);
        await _sut.As(Caller, submitterId).AttachFileToLineAsync(
            reportId, lineId, "receipt.pdf", "application/pdf", stream);

        var submitted = (await _sut.As(Caller, submitterId).SubmitAsync(reportId)).Succeeded;
        if (!submitted) throw new InvalidOperationException("SeedApprovedReportWithAttachmentAsync: SubmitAsync returned false");

        var approved = (await _review.As(Caller, Guid.NewGuid()).ApproveAsync(reportId, null, maxAmount)).Succeeded;
        if (!approved) throw new InvalidOperationException("SeedApprovedReportWithAttachmentAsync: ApproveAsync returned false");

        return reportId;
    }

    /// <summary>
    /// Stubs the active budget year and one category on <c>IBudgetService</c>. Builds the
    /// contract DTOs directly: Budget's entities are internal to <c>Humans.Budget</c>.
    /// </summary>
    private (BudgetYearDetail Year, BudgetCategorySnapshot Category) SetupActiveYear()
    {
        var teamId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var yearId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();

        var yearDetail = new BudgetYearDetail(
            yearId,
            "2026",
            "Test Year 2026",
            BudgetYearStatus.Active,
            false,
            [
                new BudgetGroupDetail(
                    groupId,
                    yearId,
                    "Test Group",
                    0,
                    false,
                    false,
                    false,
                    null,
                    [
                        new BudgetCategoryDetail(
                            categoryId,
                            "Test Category",
                            0m,
                            ExpenditureType.CapEx,
                            teamId,
                            0,
                            [])
                    ])
            ]);

        var category = MakeCategorySnapshot(categoryId, teamId, "Test Category", groupId, yearId);

        _budgetService.GetActiveYearAsync(Arg.Any<CancellationToken>()).Returns(yearDetail);
        _budgetService.GetYearByIdAsync(yearId).Returns(yearDetail);
        _budgetService.GetCategoryByIdAsync(categoryId, Arg.Any<CancellationToken>()).Returns(category);
        StubExpenseAccounts((categoryId, CategoryAccountNumber, CategoryAccountId));

        return (yearDetail, category);
    }

    /// <summary>
    /// Stubs Finance's expense-account list and category map: one budget-category account per
    /// <paramref name="categoryAccounts"/> entry, plus <see cref="OtherAccountNumber"/> as the one
    /// managed account outside the budget.
    /// </summary>
    private void StubExpenseAccounts(params (Guid CategoryId, int AccountNumber, string AccountId)[] categoryAccounts)
    {
        var options = categoryAccounts
            .Select(a => new ExpenseAccountOption(a.AccountNumber, a.AccountId, $"Category {a.AccountNumber}", IsBudgetCategory: true, IsActive: true))
            .Append(new ExpenseAccountOption(OtherAccountNumber, OtherAccountId, "Other account", IsBudgetCategory: false, IsActive: true))
            .ToList();
        _finance.ListExpenseAccountsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(options);
        _finance.GetCategoryMapAsync(Arg.Any<CancellationToken>()).Returns(categoryAccounts
            .Select(a => new CategoryAccountRow(a.CategoryId, null, null, a.AccountNumber, a.AccountId, $"tag-{a.AccountNumber}", FakeNow))
            .ToList());
    }

    /// <summary>
    /// A non-null <paramref name="budgetYearId"/> fills in the group/year chain, which is how the
    /// service checks that a pending report's new category belongs to that report's own year.
    /// </summary>
    private static BudgetCategorySnapshot MakeCategorySnapshot(
        Guid id, Guid? teamId, string name = "Cat", Guid? groupId = null, Guid? budgetYearId = null)
    {
        var group = groupId ?? Guid.NewGuid();
        return new(
            id,
            group,
            name,
            0m,
            ExpenditureType.CapEx,
            teamId,
            0,
            budgetYearId is { } yearId
                ? new BudgetCategoryGroupSnapshot(yearId, "Test Group", false, false, null)
                : null,
            []);
    }

    private void SetupUser(Guid userId, string displayName, string iban)
    {
        var nameParts = displayName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var firstName = nameParts.Length > 0 ? nameParts[0] : displayName;
        var lastName = nameParts.Length > 1 ? nameParts[1] : "Tester";

        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(userId, UserFixtures.Profile(), burnerName: displayName, firstName: firstName, lastName: lastName));
        _finance.GetIbanAsync(userId, Arg.Any<CancellationToken>()).Returns(iban);
    }

    private void SetupCoordinatorAuthz(Guid categoryId, Guid teamId, Guid coordinatorUserId)
    {
        _budgetService.GetCategoryByIdAsync(categoryId, Arg.Any<CancellationToken>())
            .Returns(MakeCategorySnapshot(categoryId, teamId));
        _permissions.HoldsAsync(coordinatorUserId, ExpensesPermissions.Endorse, new Owner(TeamOwner.Kind, teamId), Arg.Any<CancellationToken>()).Returns(true);
    }

    /// <summary>A report withdrawn after approval before that was refused: the row exists in
    /// production, but no current code path produces it.</summary>
    private async Task MarkWithdrawnAfterApprovalAsync(Guid reportId)
    {
        await using var ctx = new ExpensesDbContext(_expensesOptions);
        var report = await ctx.ExpenseReports.SingleAsync(r => r.Id == reportId);
        report.Status = ExpenseReportStatus.Withdrawn;
        await ctx.SaveChangesAsync();
    }

    [HumansFact]
    public async Task ReassignAsync_MergedAwayAccount_MovesItsReports()
    {
        var mergedAway = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        await SeedReportWithStatusAsync(reportId, mergedAway, Guid.NewGuid(), Guid.NewGuid(),
            ExpenseReportStatus.Submitted, payeeIban: "ES9121000418450200051332");

        await _sut.ReassignAsync(mergedAway, survivor, Guid.NewGuid(), _clock.GetCurrentInstant(), CancellationToken.None);
        await _sut.ReassignAsync(mergedAway, survivor, Guid.NewGuid(), _clock.GetCurrentInstant(), CancellationToken.None);

        var moved = await _expenseRepo.GetByIdAsync(reportId);
        moved!.SubmitterUserId.Should().Be(survivor);
        moved.PayeeIban.Should().Be("ES9121000418450200051332");
    }

    private async Task SeedReportWithStatusAsync(
        Guid reportId, Guid submitter, Guid categoryId, Guid yearId,
        ExpenseReportStatus status, string payeeIban = "", decimal total = 0m)
    {
        var now = Instant.FromUtc(2026, 5, 1, 0, 0);
        var report = new ExpenseReport
        {
            Id = reportId,
            SubmitterUserId = submitter,
            BudgetCategoryId = categoryId,
            BudgetYearId = yearId,
            Status = status,
            PayeeIban = payeeIban,
            Total = total,
            CreatedAt = now,
            UpdatedAt = now
        };
        await using var ctx = new ExpensesDbContext(_expensesOptions);
        ctx.ExpenseReports.Add(report);
        await ctx.SaveChangesAsync();
    }

    private static ExpenseAttachment MakeAttachment(Guid uploaderId) => new()
    {
        Id = Guid.NewGuid(),
        OriginalFileName = "receipt.pdf",
        Extension = ".pdf",
        ContentType = "application/pdf",
        SizeBytes = 1024,
        UploadedByUserId = uploaderId,
        UploadedAt = Instant.FromUtc(2026, 5, 1, 0, 0)
    };
    private sealed class FailReceiptReacceptance : SaveChangesInterceptor
    {
        private bool _armed = true;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_armed && eventData.Context!.ChangeTracker.Entries<ExpenseLine>()
                .Any(e => !e.Entity.Declined && e.Property(l => l.DeclinedAt).IsModified))
            {
                _armed = false;
                throw new IOException("receipt reacceptance save failed");
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FailAfterCommit : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (!Armed) return ValueTask.FromResult(result);
            Armed = false;
            throw new IOException("save committed before failing");
        }
    }

    private sealed class DisconnectAfterCommit(CancellationTokenSource request) : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (Armed) await request.CancelAsync();
            return result;
        }
    }
    [HumansTheory]
    [InlineData(false, ExpenseLineType.Receipt, "1.005")]
    [InlineData(false, ExpenseLineType.Invoice, "9.999")]
    [InlineData(true, ExpenseLineType.Receipt, "1.005")]
    [InlineData(true, ExpenseLineType.Invoice, "9.999")]
    public async Task LineAmounts_RefuseFractionalCents_WithoutChangingTheReport(
        bool edit, ExpenseLineType type, string rawAmount)
    {
        SetupActiveYear();
        var owner = Guid.NewGuid();
        var id = (await _sut.As(Caller, owner).CreateDraftAsync(owner, CategoryAccountNumber, "Claim")).ReportId!.Value;
        var lineId = (await _sut.As(Caller, owner).AddLineAsync(id, "Original", 10m, type)).LineId!.Value;
        var amount = decimal.Parse(rawAmount, CultureInfo.InvariantCulture);
        _auditLog.ClearReceivedCalls();

        var error = edit
            ? (await _sut.As(Caller, owner).UpdateLineAsync(id, lineId, "Changed", amount)).Error
            : (await _sut.As(Caller, owner).AddLineAsync(id, "Extra", amount, type)).Error;

        error.Should().NotBeNull();
        error.ResourceKey.Should().Be("Expenses_Validation_AmountPrecision");
        var loaded = (await _sut.GetAsync(id))!;
        loaded.Total.Should().Be(10m);
        loaded.Lines.Should().ContainSingle().Which.Description.Should().Be("Original");
        _auditLog.ReceivedCalls().Should().BeEmpty();
        _fileStorage.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false, "1.005", false)]
    [InlineData(true, "9.999", false)]
    [InlineData(false, "1.2300", true)]
    [InlineData(true, "1.2300", true)]
    public async Task ReviewCaps_RequireWholeCents_BeforeDecidingTheReport(
        bool approve, string rawAmount, bool expectedSuccess)
    {
        var (_, category) = SetupActiveYear();
        var id = Guid.NewGuid();
        await SeedReportWithStatusAsync(id, Guid.NewGuid(), category.Id, Guid.NewGuid(), ExpenseReportStatus.Submitted);
        var amount = decimal.Parse(rawAmount, CultureInfo.InvariantCulture);
        _auditLog.ClearReceivedCalls();

        var result = approve
            ? await _review.As(Caller, Guid.NewGuid()).ApproveAsync(id, null, amount)
            : await _review.As(Caller, Guid.NewGuid()).CoordinatorEndorseAsync(id, amount, auditReviewerLabel: "Finance admin");

        result.Succeeded.Should().Be(expectedSuccess);
        var loaded = (await _sut.GetAsync(id))!;
        if (expectedSuccess)
            loaded.MaxAmount.Should().Be(amount);
        else
        {
            result.Error!.ResourceKey.Should().Be("Expenses_Validation_AmountPrecision");
            loaded.Status.Should().Be(ExpenseReportStatus.Submitted);
            loaded.MaxAmount.Should().BeNull();
            _auditLog.ReceivedCalls().Should().BeEmpty();
            _emailService.ReceivedCalls().Should().BeEmpty();
            (await _expenseRepo.GetLatestOutboxForReportAsync(id)).Should().BeNull();
        }
    }

    // The pre-approval hook (docs/features/global/preapprovals.md): a report filed against a grant books to the
    // grant's account, claims it at submit, releases it on withdraw, consumes it on approve, and never moves a grant
    // on its own when the deadline passes.
    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Submit_SharedGrant_IsHeldThroughTransactionCompletionAcrossScopes(bool rollbackFirst)
    {
        var owner = Guid.NewGuid();
        var grant = MakeGrant();
        var firstId = await CreateSubmittableGrantDraftAsync(owner, grant);
        var nextId = await CreateSubmittableGrantDraftAsync(owner, grant);
        Guid? committedHolder = null;
        _preapprovals.GetGrantsAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            [grant with { HolderUserId = owner, Status = committedHolder is null ? GrantStatus.Open : GrantStatus.Claimed, ClaimableToday = committedHolder is null }]);
        _preapprovalWrites.ClaimAsync(grant.Id, Arg.Any<Guid>(), owner,
            CancellationToken.None, afterCommit: Arg.Any<Action<Func<CancellationToken, Task>>>()).Returns(call =>
        {
            var reportId = call.ArgAt<Guid>(1);
            if (committedHolder is { } held && held != reportId)
                return Task.FromResult(new PreapprovalWriteResult(Refusal: "Held by another report"));
            System.Transactions.Transaction.Current.Should().NotBeNull();
            call.ArgAt<Action<Func<CancellationToken, Task>>>(4)(token =>
            {
                System.Transactions.Transaction.Current.Should().BeNull();
                token.Should().Be(CancellationToken.None);
                committedHolder = reportId;
                return Task.CompletedTask;
            });
            return Task.FromResult(new PreapprovalWriteResult(grant));
        });
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = Substitute.For<IExpenseRepository>();
        repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => _expenseRepo.GetByIdAsync(call.Arg<Guid>(), call.Arg<CancellationToken>()));
        repository.SubmitAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Instant>(),
            Arg.Any<ExpenseBooking?>(), Arg.Any<decimal?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var id = call.ArgAt<Guid>(0);
            if (id == firstId)
            {
                saving.SetResult();
                await release.Task.WaitAsync(TestContext.Current.CancellationToken);
                if (rollbackFirst) throw new IOException("Report save failed");
            }
            return await _expenseRepo.SubmitAsync(id, call.ArgAt<string>(1), call.ArgAt<string>(2),
                call.ArgAt<Instant>(3), call.ArgAt<ExpenseBooking?>(4), call.ArgAt<decimal?>(5), call.Arg<CancellationToken>());
        });
        ExpenseReportService ScopedService() => new(repository, _expenseCaller, _fileStorage, _budgetService,
            _userService, _roles, _auditLog, Substitute.For<IAuditViewerService>(),
            _holdedService, _finance, _financeWrite, _preapprovals, _preapprovalWrites, _clock,
            NullLogger<ExpenseReportService>.Instance, Options.Create(new TravelReimbursementConfig()));
        var first = ScopedService().As(Caller, owner).SubmitAsync(firstId);
        await saving.Task.WaitAsync(TestContext.Current.CancellationToken);
        var next = ScopedService().As(Caller, owner).SubmitAsync(nextId);
        release.SetResult();

        var results = await Task.WhenAll(first, next).WaitAsync(TestContext.Current.CancellationToken);

        results[0].Succeeded.Should().Be(!rollbackFirst);
        results[1].Succeeded.Should().Be(rollbackFirst);
        committedHolder.Should().Be(rollbackFirst ? nextId : firstId);
        var firstReport = (await _expenseRepo.GetByIdAsync(firstId))!;
        var nextReport = (await _expenseRepo.GetByIdAsync(nextId))!;
        firstReport.Status.Should().Be(rollbackFirst ? ExpenseReportStatus.Draft : ExpenseReportStatus.Submitted);
        nextReport.Status.Should().Be(rollbackFirst ? ExpenseReportStatus.Submitted : ExpenseReportStatus.Draft);
    }

    private const int GrantAccountNumber = 62900500;
    private const string GrantAccountId = "acc-grant";
    /// <summary>FakeNow is 2026-05-10 12:00 UTC: 14:00 in Madrid, so today is the 10th.</summary>
    private static readonly LocalDate GrantToday = new(2026, 5, 10);

    /// <summary>Held by nobody until <see cref="StubClaimable"/> hands it to a submitter.</summary>
    private static GrantOption MakeGrant(
        Guid? id = null, GrantStatus status = GrantStatus.Open, decimal maxAmount = 150m, LocalDate? claimBy = null)
    {
        var deadline = claimBy ?? GrantToday.PlusDays(10);
        return new(id ?? Guid.NewGuid(), Guid.Empty, [], "Burner bus", "Driver", maxAmount, GrantAccountNumber,
            GrantAccountId, deadline, status, status == GrantStatus.Open && GrantToday <= deadline);
    }

    /// <summary>What Preapprovals publishes for this grant from now on; a status other than Open is never claimable.</summary>
    private void PutGrant(GrantOption grant) =>
        _grantStore[grant.Id] = grant with { ClaimableToday = grant.ClaimableToday && grant.Status == GrantStatus.Open };

    private void StubNothingClaimable(Guid person)
    {
        foreach (var g in _grantStore.Values.Where(g => g.HolderUserId == person).ToList())
            _grantStore[g.Id] = g with { ClaimableToday = false };
    }

    private void ManageGrant(Guid manager, GrantOption grant)
    {
        var current = _grantStore.GetValueOrDefault(grant.Id, grant);
        _grantStore[grant.Id] = current with { ManagerUserIds = [.. current.ManagerUserIds, manager] };
    }

    private List<bool> TrackPreapprovalCompletions()
    {
        var completed = new List<bool>();
        void Collect(NSubstitute.Core.CallInfo call)
        {
            if (System.Transactions.Transaction.Current is not { } current) return;
            var transaction = current.Clone();
            call.ArgAt<Action<Func<CancellationToken, Task>>>(4)(token =>
            {
                using (transaction)
                    completed.Add(System.Transactions.Transaction.Current is null
                        && transaction.TransactionInformation.Status == System.Transactions.TransactionStatus.Committed
                        && !token.CanBeCanceled);
                return Task.CompletedTask;
            });
        }
        _preapprovalWrites.WhenForAnyArgs(writer => writer.ClaimAsync(default, default, default, default, default!)).Do(Collect);
        _preapprovalWrites.WhenForAnyArgs(writer => writer.ReleaseAsync(default, default, default, default, default!)).Do(Collect);
        _preapprovalWrites.WhenForAnyArgs(writer => writer.ConsumeAsync(default, default, default, default, default!)).Do(Collect);
        return completed;
    }

    /// <summary>The grant is the submitter's to file against today.</summary>
    private void StubClaimable(Guid submitter, params GrantOption[] grants)
    {
        foreach (var g in grants)
            _grantStore[g.Id] = g with { HolderUserId = submitter, ClaimableToday = true };
    }

    private async Task<Guid> CreateGrantDraftAsync(Guid submitter, GrantOption grant)
    {
        StubClaimable(submitter, grant);
        var result = await _sut.As(Caller, submitter).CreateDraftAsync(submitter, 0, "Project X", grant.Id);
        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        return result.ReportId!.Value;
    }

    /// <summary>A submittable draft on the grant: one receipt line with its file, a payee profile.</summary>
    private async Task<Guid> CreateSubmittableGrantDraftAsync(Guid submitter, GrantOption grant)
    {
        var id = await CreateGrantDraftAsync(submitter, grant);
        var lineId = (await _sut.As(Caller, submitter).AddLineAsync(id, "Fuel", 120m)).LineId!.Value;
        await _expenseRepo.ReplaceLineAttachmentAsync(id, lineId, MakeAttachment(submitter));
        SetupUser(submitter, "Alice Tester", "ES9121000418450200051332");
        return id;
    }

    private async Task SeedGrantReportAsync(Guid reportId, Guid submitter, Guid grantId, ExpenseReportStatus status, decimal? maxAmount = null)
    {
        var now = Instant.FromUtc(2026, 5, 1, 0, 0);
        await using var ctx = new ExpensesDbContext(_expensesOptions);
        ctx.ExpenseReports.Add(new ExpenseReport
        {
            Id = reportId,
            SubmitterUserId = submitter,
            HoldedAccountNumber = GrantAccountNumber,
            HoldedAccountId = GrantAccountId,
            PreapprovalGrantId = grantId,
            Note = "Project X",
            Status = status,
            MaxAmount = maxAmount,
            Total = 120m,
            CreatedAt = now,
            UpdatedAt = now
        });
        await ctx.SaveChangesAsync();
    }

    [HumansFact]
    public async Task CreateDraft_WithGrant_UsesGrantAccount()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant();

        var id = await CreateGrantDraftAsync(submitter, grant);

        var loaded = await _sut.GetAsync(id);
        loaded!.PreapprovalGrantId.Should().Be(grant.Id);
        loaded.HoldedAccountNumber.Should().Be(GrantAccountNumber);
        loaded.HoldedAccountId.Should().Be(GrantAccountId);
        loaded.BudgetCategoryId.Should().BeNull("a pre-approved report is first reviewed by its program's managers, not a budget coordinator");
        loaded.BudgetYearId.Should().BeNull();
        loaded.MaxAmount.Should().BeNull("the cap is stamped at submit, not at draft");
        await _finance.DidNotReceive().ListExpenseAccountsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CreateDraft_WithGrant_RefusesOneTheSubmitterCannotClaim()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var someoneElsesGrant = MakeGrant();
        StubNothingClaimable(submitter);
        PutGrant(someoneElsesGrant);

        var result = await _sut.As(Caller, submitter).CreateDraftAsync(submitter, CategoryAccountNumber, "Project X", someoneElsesGrant.Id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_PreapprovalNotTheirs");
        (await _sut.GetForSubmitterAsync(submitter)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task CreateDraft_OnBehalf_UsesMembersGrants()
    {
        SetupActiveYear();
        var member = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var adminsGrant = MakeGrant();
        StubClaimable(admin, adminsGrant);
        StubNothingClaimable(member);

        var result = await _sut.As(Caller, admin).CreateDraftAsync(member, 0, "Project X", adminsGrant.Id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_PreapprovalNotTheirs");
    }

    [HumansFact]
    public async Task UpdateDraft_HeldGrantUnclaimable_IsKept()
    {
        // A rejected report corrected after the deadline keeps the grant it filed in time.
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant();
        var id = await CreateGrantDraftAsync(submitter, grant);
        StubNothingClaimable(submitter);
        PutGrant(grant with { Status = GrantStatus.Claimed });

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, 0, "fixed", grant.Id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        var loaded = await _sut.GetAsync(id);
        loaded!.PreapprovalGrantId.Should().Be(grant.Id);
        loaded.Note.Should().Be("fixed");
    }

    [HumansFact]
    public async Task UpdateDraft_DroppingTheGrant_BooksFromTheAccountAgain()
    {
        var (year, category) = SetupActiveYear();
        var submitter = Guid.NewGuid();
        var id = await CreateGrantDraftAsync(submitter, MakeGrant());

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, CategoryAccountNumber, null, null);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        var loaded = await _sut.GetAsync(id);
        loaded!.PreapprovalGrantId.Should().BeNull();
        loaded.HoldedAccountNumber.Should().Be(CategoryAccountNumber);
        loaded.BudgetCategoryId.Should().Be(category.Id);
        loaded.BudgetYearId.Should().Be(year.Id);
    }

    [HumansTheory]
    [InlineData(ExpenseReportStatus.Draft, 62900600, "acc-new-program")]
    [InlineData(ExpenseReportStatus.Submitted, GrantAccountNumber, GrantAccountId)]
    [InlineData(ExpenseReportStatus.CoordinatorEndorsed, GrantAccountNumber, GrantAccountId)]
    public async Task UpdateDraft_ProgramAccountChange_KeepsSubmittedStamp(
        ExpenseReportStatus status, int expectedAccountNumber, string expectedAccountId)
    {
        var submitter = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var held = MakeGrant(status: GrantStatus.Claimed);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, held.Id, status, maxAmount: 150m);
        PutGrant(held with { HoldedAccountNumber = 62900600, HoldedAccountId = "acc-new-program" });

        var result = await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(id, GrantAccountNumber, "Corrected subject", held.Id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        var loaded = await _sut.GetAsync(id);
        loaded!.HoldedAccountNumber.Should().Be(expectedAccountNumber);
        loaded.HoldedAccountId.Should().Be(expectedAccountId);
        loaded.MaxAmount.Should().Be(150m);
        loaded.BudgetCategoryId.Should().BeNull();
        loaded.BudgetYearId.Should().BeNull();
        loaded.Note.Should().Be("Corrected subject");
    }

    [HumansFact]
    public async Task UpdateDraft_PastDraft_RefusesChangingTheGrantOrAccount()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var held = MakeGrant();
        var other = MakeGrant();
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, held.Id, ExpenseReportStatus.Submitted);
        StubClaimable(submitter, held, other);

        var swapped = await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(id, GrantAccountNumber, null, other.Id);
        var rebooked = await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(id, OtherAccountNumber, null, held.Id);
        var noteOnly = await _sut.As(Caller, AsFinance(admin)).UpdateHeaderAsync(id, GrantAccountNumber, "note", held.Id);

        swapped.Error!.ResourceKey.Should().Be("Expenses_Validation_PreapprovalLocked");
        rebooked.Error!.ResourceKey.Should().Be("Expenses_Validation_PreapprovalLocked");
        noteOnly.Succeeded.Should().BeTrue(noteOnly.Error?.ResourceKey);
        var loaded = await _sut.GetAsync(id);
        loaded!.PreapprovalGrantId.Should().Be(held.Id);
        loaded.HoldedAccountNumber.Should().Be(GrantAccountNumber);
        loaded.Note.Should().Be("note");
    }

    [HumansFact]
    public async Task Submit_WithGrant_ClaimsThenRestamps()
    {
        var completed = TrackPreapprovalCompletions();
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(maxAmount: 150m);
        var id = await CreateSubmittableGrantDraftAsync(submitter, grant);
        // The program changed since the draft: what the grant says now is what the report carries.
        _preapprovalWrites.ClaimAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>())
            .Returns(new PreapprovalWriteResult(grant with { MaxAmount = 130m, HoldedAccountNumber = 62900510, HoldedAccountId = "acc-grant-2" }));

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        var loaded = await _sut.GetAsync(id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Submitted);
        loaded.HoldedAccountNumber.Should().Be(62900510);
        loaded.HoldedAccountId.Should().Be("acc-grant-2");
        loaded.MaxAmount.Should().Be(130m);
        loaded.Payable.Should().Be(120m, "receipts under the cap pay in full");
        loaded.BudgetCategoryId.Should().BeNull();
        completed.Should().Equal(true);
    }

    [HumansFact]
    public async Task CoordinatorQueue_ExcludesPreapprovedReportsOutsideTheViewersPrograms()
    {
        var submitter = Guid.NewGuid();
        var grant = MakeGrant();
        var reportId = Guid.NewGuid();
        await SeedGrantReportAsync(reportId, submitter, grant.Id, ExpenseReportStatus.Submitted, maxAmount: 150m);
        var otherManager = Guid.NewGuid();
        _userService.GetUserInfoAsync(otherManager, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = otherManager }, [], [], null));
        ManageGrant(otherManager, MakeGrant());

        (await _expenseRepo.GetByIdAsync(reportId))!.Status.Should().Be(ExpenseReportStatus.Submitted);
        (await _review.As(Caller, otherManager).GetCoordinatorQueueAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Endorse_ProgramManager_KeepsGrantAsCeiling()
    {
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(maxAmount: 150m);
        PutGrant(grant);
        var reportId = Guid.NewGuid();
        await SeedGrantReportAsync(reportId, submitter, grant.Id, ExpenseReportStatus.Submitted, maxAmount: 150m);
        var manager = Guid.NewGuid();
        _userService.GetUserInfoAsync(manager, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = manager }, [], [], null));
        ManageGrant(manager, grant);

        (await _review.As(Caller, manager).GetCoordinatorQueueAsync())
            .Should().ContainSingle(r => r.Id == reportId);

        var over = await _review.As(Caller, manager).CoordinatorEndorseAsync(reportId, 151m);
        over.Error!.OperatorMessage.Should().Contain("cannot exceed the pre-approved 150.00");

        (await _review.As(Caller, manager).CoordinatorEndorseAsync(reportId, null))
            .Succeeded.Should().BeTrue();
        var endorsed = await _sut.GetAsync(reportId);
        endorsed!.Status.Should().Be(ExpenseReportStatus.CoordinatorEndorsed);
        endorsed.MaxAmount.Should().Be(150m, "a blank cap keeps the pre-approved amount");
        await _auditLog.Received(1).LogAsync(ExpensesAuditActions.ExpenseEndorse, Arg.Any<string>(), reportId,
            Arg.Is<string>(d => d.StartsWith("Pre-approval manager endorsed", StringComparison.Ordinal)), manager);
        (await _review.As(Caller, manager).GetCoordinatorQueueAsync())
            .Should().BeEmpty("only Submitted reports wait on the first review");
    }

    [HumansFact]
    public async Task CoordinatorReject_ProgramManager_ReturnsToDraftKeepsGrant()
    {
        var submitter = Guid.NewGuid();
        var grant = MakeGrant();
        var reportId = Guid.NewGuid();
        await SeedGrantReportAsync(reportId, submitter, grant.Id, ExpenseReportStatus.Submitted, maxAmount: 150m);
        var manager = Guid.NewGuid();
        ManageGrant(manager, grant);

        (await _review.As(Caller, manager).CoordinatorRejectAsync(reportId, "Receipt unreadable"))
            .Succeeded.Should().BeTrue();

        (await _sut.GetAsync(reportId))!.Status.Should().Be(ExpenseReportStatus.Draft);
        await _preapprovalWrites.DidNotReceiveWithAnyArgs().ReleaseAsync(default, default, default, default, Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansFact]
    public async Task Submit_GrantAfterDeadline_IsRefused()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(claimBy: GrantToday.PlusDays(-1));
        var id = await CreateSubmittableGrantDraftAsync(submitter, grant);
        StubNothingClaimable(submitter);

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_PreapprovalDeadlinePassed");
        result.Error.Arguments.Should().ContainSingle().Which.Should().Be("2026-05-09");
        await _preapprovalWrites.DidNotReceive().ClaimAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Draft);
    }

    [HumansFact]
    public async Task Submit_GrantOnDeadlineDay_Claims()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(claimBy: GrantToday);
        var id = await CreateSubmittableGrantDraftAsync(submitter, grant);
        _preapprovalWrites.ClaimAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>()).Returns(new PreapprovalWriteResult(grant));

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
    }

    [HumansFact]
    public async Task Submit_GrantHeldByReport_ResubmitsPastDeadline()
    {
        // A rejection does not undo a claim filed in time: the grant stays Claimed by the report
        // and ClaimAsync is idempotent for it, deadline or not.
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(claimBy: GrantToday.PlusDays(-5));
        var id = await CreateSubmittableGrantDraftAsync(submitter, grant);
        PutGrant(grant with { Status = GrantStatus.Claimed });
        _preapprovalWrites.ClaimAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>()).Returns(new PreapprovalWriteResult(grant));

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        await _preapprovalWrites.Received(1).ClaimAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansTheory]
    [InlineData(GrantStatus.Revoked, "Expenses_Validation_PreapprovalRevoked")]
    [InlineData(GrantStatus.Consumed, "Expenses_Validation_PreapprovalUsed")]
    [InlineData(GrantStatus.Declined, "Expenses_Validation_PreapprovalDeclined")]
    public async Task Submit_GrantNotOpen_IsRefused(GrantStatus status, string expectedKey)
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant();
        var id = await CreateSubmittableGrantDraftAsync(submitter, grant);
        PutGrant(grant with { Status = status });

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Error!.ResourceKey.Should().Be(expectedKey);
        await _preapprovalWrites.DidNotReceive().ClaimAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Draft);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrantTransition_DependencyFailure_UsesGenericFailureWithoutChangingReport(bool approve)
    {
        SetupActiveYear();
        var actor = Guid.NewGuid();
        var grant = MakeGrant();
        var id = approve ? Guid.NewGuid() : await CreateSubmittableGrantDraftAsync(actor, grant);
        if (approve)
            await SeedGrantReportAsync(id, actor, grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant with { Status = GrantStatus.Claimed });
        var failure = new InvalidOperationException("Private persistence failure");
        _preapprovalWrites.ClaimAsync(grant.Id, id, actor, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>()).ThrowsAsync(failure);
        _preapprovalWrites.ConsumeAsync(grant.Id, id, actor, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>()).ThrowsAsync(failure);

        var result = approve
            ? await _review.As(Caller, actor).ApproveAsync(id, null, null)
            : await _sut.As(Caller, actor).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error.Should().BeNull();
        (await _sut.GetAsync(id))!.Status
            .Should().Be(approve ? ExpenseReportStatus.Submitted : ExpenseReportStatus.Draft);
        (await _expenseRepo.GetLatestOutboxForReportAsync(id)).Should().BeNull();
    }

    [HumansFact]
    public async Task Submit_GrantClaimRefused_LeavesDraft()
    {
        // Claimed by another report between the pre-check and the claim: Preapprovals is the gate.
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant();
        var id = await CreateSubmittableGrantDraftAsync(submitter, grant);
        PutGrant(grant with { Status = GrantStatus.Claimed });
        _preapprovalWrites.ClaimAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>())
            .Returns(new PreapprovalWriteResult(Refusal: "Grant is already held by another expense report."));

        var result = await _sut.As(Caller, submitter).SubmitAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Validation_PreapprovalClaimedElsewhere");
        var loaded = await _sut.GetAsync(id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Draft);
        loaded.MaxAmount.Should().BeNull();
    }

    [HumansFact]
    public async Task Approve_GrantBlankCap_UsesGrantAmount()
    {
        var completed = TrackPreapprovalCompletions();
        SetupActiveYear();
        var actor = Guid.NewGuid();
        var grant = MakeGrant(maxAmount: 140m);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, Guid.NewGuid(), grant.Id, ExpenseReportStatus.Submitted, maxAmount: 150m);
        PutGrant(grant with { Status = GrantStatus.Claimed });

        var result = await _review.As(Caller, actor).ApproveAsync(id, null, null);

        result.Succeeded.Should().BeTrue(result.Error?.OperatorMessage);
        var loaded = await _sut.GetAsync(id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Approved);
        loaded.MaxAmount.Should().Be(140m, "the grant's amount as it is now, not the stamp from submit");
        await _preapprovalWrites.Received(1).ConsumeAsync(grant.Id, id, actor, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        (await _expenseRepo.GetLatestOutboxForReportAsync(id))
            .Should().NotBeNull("the Holded push is queued like any approval");
        completed.Should().Equal(true);
    }

    [HumansFact]
    public async Task Approve_GrantLowerCap_IsAllowed()
    {
        SetupActiveYear();
        var grant = MakeGrant(maxAmount: 150m);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, Guid.NewGuid(), grant.Id, ExpenseReportStatus.Submitted, maxAmount: 150m);
        PutGrant(grant with { Status = GrantStatus.Claimed });

        var result = await _review.As(Caller, Guid.NewGuid()).ApproveAsync(id, null, 100m);

        result.Succeeded.Should().BeTrue(result.Error?.OperatorMessage);
        (await _sut.GetAsync(id))!.MaxAmount.Should().Be(100m);
    }

    [HumansFact]
    public async Task Approve_CapAboveGrant_IsRefused()
    {
        SetupActiveYear();
        var grant = MakeGrant(maxAmount: 150m);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, Guid.NewGuid(), grant.Id, ExpenseReportStatus.Submitted, maxAmount: 150m);
        PutGrant(grant with { Status = GrantStatus.Claimed });

        var result = await _review.As(Caller, Guid.NewGuid()).ApproveAsync(id, null, 150.01m);

        result.Succeeded.Should().BeFalse();
        result.Error!.OperatorMessage.Should().Contain("150.00");
        await _preapprovalWrites.DidNotReceive().ConsumeAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansFact]
    public async Task Approve_GrantAccountOverride_IsRefused()
    {
        SetupActiveYear();
        var grant = MakeGrant();
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, Guid.NewGuid(), grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant with { Status = GrantStatus.Claimed });

        var result = await _review.As(Caller, Guid.NewGuid()).ApproveAsync(id, OtherAccountNumber, null);

        result.Succeeded.Should().BeFalse();
        result.Error!.OperatorMessage.Should().Contain("locked");
        await _preapprovalWrites.DidNotReceive().ConsumeAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        var loaded = await _sut.GetAsync(id);
        loaded!.Status.Should().Be(ExpenseReportStatus.Submitted);
        loaded.HoldedAccountNumber.Should().Be(GrantAccountNumber);
    }

    [HumansFact]
    public async Task Approve_GrantOwnAccount_IsNotOverride()
    {
        SetupActiveYear();
        var grant = MakeGrant();
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, Guid.NewGuid(), grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant with { Status = GrantStatus.Claimed });

        var result = await _review.As(Caller, Guid.NewGuid()).ApproveAsync(id, GrantAccountNumber, null);

        result.Succeeded.Should().BeTrue(result.Error?.OperatorMessage);
    }

    [HumansFact]
    public async Task Approve_GrantConsumeRefused_StaysPending()
    {
        SetupActiveYear();
        var grant = MakeGrant();
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, Guid.NewGuid(), grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant with { Status = GrantStatus.Revoked });
        _preapprovalWrites.ConsumeAsync(grant.Id, id, Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>())
            .Returns(new PreapprovalWriteResult(Refusal: "Grant was revoked."));

        var result = await _review.As(Caller, Guid.NewGuid()).ApproveAsync(id, null, null);

        result.Succeeded.Should().BeFalse();
        result.Error!.OperatorMessage.Should().Contain("Reject the report");
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Submitted);
        (await _expenseRepo.GetLatestOutboxForReportAsync(id)).Should().BeNull();
    }

    [HumansFact]
    public async Task FinanceReject_WithGrant_LeavesTheGrantClaimed()
    {
        SetupActiveYear();
        var grant = MakeGrant();
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, Guid.NewGuid(), grant.Id, ExpenseReportStatus.Submitted);

        var result = await _review.As(Caller, Guid.NewGuid()).FinanceRejectAsync(id, "Receipt unreadable");

        result.Succeeded.Should().BeTrue();
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Draft);
        await _preapprovalWrites.DidNotReceive().ReleaseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        await _preapprovalWrites.DidNotReceive().ConsumeAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansFact]
    public async Task Withdraw_BeforeApproval_ReleasesTheGrant()
    {
        var completed = TrackPreapprovalCompletions();
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Claimed);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant);

        var result = await _sut.As(Caller, submitter).WithdrawAsync(id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Withdrawn);
        await _preapprovalWrites.Received(1).ReleaseAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        completed.Should().Equal(true);
    }

    [HumansFact]
    public async Task Withdraw_AfterApproval_IsRefused()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant();
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Approved);

        var result = await _sut.As(Caller, submitter).WithdrawAsync(id);

        result.Succeeded.Should().BeFalse();
        result.Error!.ResourceKey.Should().Be("Expenses_Flash_WithdrawFailed");
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Approved);
        await _preapprovalWrites.DidNotReceive().ReleaseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansFact]
    public async Task Withdraw_WhenTheReleaseIsRefused_LeavesTheReportPending()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Claimed);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant);
        _preapprovalWrites.ReleaseAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>())
            .Returns(new PreapprovalWriteResult(Refusal: "Grant is not held by this report."));

        var result = await _sut.As(Caller, submitter).WithdrawAsync(id);

        result.Succeeded.Should().BeFalse();
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansFact]
    public async Task Withdraw_GrantRevoked_WithdrawsWithoutRelease()
    {
        // Revoke keeps the report pending; the member must still be able to take it back.
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Revoked);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Submitted);
        PutGrant(grant);

        var result = await _sut.As(Caller, submitter).WithdrawAsync(id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        (await _sut.GetAsync(id))!.Status.Should().Be(ExpenseReportStatus.Withdrawn);
        await _preapprovalWrites.DidNotReceive().ReleaseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansFact]
    public async Task UpdateDraft_DropClaimedGrant_ReleasesIt()
    {
        var completed = TrackPreapprovalCompletions();
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Claimed);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Draft);
        PutGrant(grant);
        StubNothingClaimable(submitter);

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, CategoryAccountNumber, null, null);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        (await _sut.GetAsync(id))!.PreapprovalGrantId.Should().BeNull();
        await _preapprovalWrites.Received(1).ReleaseAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
        completed.Should().Equal(true);
    }

    [HumansFact]
    public async Task UpdateDraft_SwapClaimedGrant_ReleasesOld()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var old = MakeGrant(status: GrantStatus.Claimed);
        var other = MakeGrant();
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, old.Id, ExpenseReportStatus.Draft);
        StubClaimable(submitter, other);
        PutGrant(old);

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, 0, null, other.Id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        (await _sut.GetAsync(id))!.PreapprovalGrantId.Should().Be(other.Id);
        await _preapprovalWrites.Received(1).ReleaseAsync(old.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansFact]
    public async Task UpdateDraft_KeepClaimedGrant_ReleasesNothing()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Claimed);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Draft);
        PutGrant(grant);
        StubNothingClaimable(submitter);

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, 0, "Fixed the receipt", grant.Id);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        await _preapprovalWrites.DidNotReceive().ReleaseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansFact]
    public async Task UpdateDraft_RevokedGrant_DropsWithoutRelease()
    {
        // docs/features/global/preapprovals.md: a draft whose grant was revoked is not stranded.
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Revoked);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Draft);
        PutGrant(grant);
        StubNothingClaimable(submitter);

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, CategoryAccountNumber, null, null);

        result.Succeeded.Should().BeTrue(result.Error?.ResourceKey);
        (await _sut.GetAsync(id))!.PreapprovalGrantId.Should().BeNull();
        await _preapprovalWrites.DidNotReceive().ReleaseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>());
    }

    [HumansFact]
    public async Task UpdateDraft_ReleaseRefused_KeepsGrant()
    {
        SetupActiveYear();
        var submitter = Guid.NewGuid();
        var grant = MakeGrant(status: GrantStatus.Claimed);
        var id = Guid.NewGuid();
        await SeedGrantReportAsync(id, submitter, grant.Id, ExpenseReportStatus.Draft);
        PutGrant(grant);
        StubNothingClaimable(submitter);
        _preapprovalWrites.ReleaseAsync(grant.Id, id, submitter, Arg.Any<CancellationToken>(), Arg.Any<Action<Func<CancellationToken, Task>>>())
            .Returns(new PreapprovalWriteResult(Refusal: "Grant is not held by this report."));

        var result = await _sut.As(Caller, submitter).UpdateHeaderAsync(id, CategoryAccountNumber, null, null);

        result.Succeeded.Should().BeFalse();
        (await _sut.GetAsync(id))!.PreapprovalGrantId.Should().Be(grant.Id);
    }

    public enum Who { Anonymous, Stranger, System }

    /// <summary>One call against a submitted report with one line, whose file is <c>attachmentId</c>.</summary>
    internal delegate Task Call(ExpenseReportServiceTests t, Guid reportId, Guid lineId, Guid attachmentId);

    private static readonly Dictionary<string, Call> Reads = new(StringComparer.Ordinal)
    {
        ["Get"] = (t, r, _, _) => t._sut.GetAsync(r),
        ["HoldedTimeline"] = (t, r, _, _) => t._sut.GetHoldedTimelineAsync(r),
        ["ReportOwningAttachment"] = (t, _, _, a) => t._sut.GetReportOwningAttachmentAsync(a),
        ["ReadAttachment"] = async (t, r, _, a) =>
            await t._sut.TryReadAttachmentAsync((await t._expenseRepo.GetByIdAsync(r))!, a),
        ["VisibleReviewQueue"] = (t, _, _, _) => t._sut.GetVisibleReviewQueueAsync(),
    };

    private static readonly Dictionary<string, Call> Writes = new(StringComparer.Ordinal)
    {
        ["CreateDraftForAnother"] = (t, _, _, _) => t._sut.CreateDraftAsync(Guid.NewGuid(), CategoryAccountNumber, "x"),
        ["UpdateHeader"] = (t, r, _, _) => t._sut.UpdateHeaderAsync(r, CategoryAccountNumber, "x"),
        ["AddLine"] = (t, r, _, _) => t._sut.AddLineAsync(r, "x", 1m),
        ["AddMileageLine"] = (t, r, _, _) => t._sut.AddMileageLineAsync(r, "A", "B", 1m),
        ["AddPerDiemLine"] = (t, r, _, _) => t._sut.AddPerDiemLineAsync(r, PerDiemKind.DayTrip, 1, null),
        ["UpdateLine"] = (t, r, l, _) => t._sut.UpdateLineAsync(r, l, "x", 1m),
        ["RemoveLine"] = (t, r, l, _) => t._sut.RemoveLineAsync(r, l),
        ["AttachFile"] = (t, r, l, _) =>
            t._sut.AttachFileToLineAsync(r, l, "receipt.pdf", "application/pdf", new MemoryStream([1])),
        ["RemoveAttachment"] = (t, r, l, _) => t._sut.RemoveAttachmentFromLineAsync(r, l),
        ["Submit"] = (t, r, _, _) => t._sut.SubmitAsync(r),
        ["Withdraw"] = (t, r, _, _) => t._sut.WithdrawAsync(r),
        ["SaveSubmitterIban"] = (t, r, _, _) => t._sut.SaveSubmitterIbanAsync(r, "ES9121000418450200051332"),
        ["CoordinatorEndorse"] = (t, r, _, _) => t._review.CoordinatorEndorseAsync(r, null),
        ["CoordinatorReject"] = (t, r, _, _) => t._review.CoordinatorRejectAsync(r, "No"),
        ["DeclineLine"] = (t, r, l, _) => t._review.DeclineLineAsync(r, l, "No"),
        ["UndoDeclineLine"] = (t, r, l, _) => t._review.UndoDeclineLineAsync(r, l),
        ["Approve"] = (t, r, _, _) => t._review.ApproveAsync(r, null, null),
        ["FinanceReject"] = (t, r, _, _) => t._review.FinanceRejectAsync(r, "No"),
        ["RequeueHoldedPush"] = (t, r, _, _) => t._review.RequeueHoldedPushAsync(r),
    };

    public static TheoryData<Who, string> ReadCases =>
        [.. Enum.GetValues<Who>().SelectMany(who => Reads.Keys.Select(read => (who, read)))
            .Where(c => !(c.who == Who.Stranger && string.Equals(c.read, "VisibleReviewQueue", StringComparison.Ordinal)))];

    /// <summary>A signed-in member withdrawing someone else's report is refused with a reason instead; see
    /// <see cref="WithdrawAsync_NotTheSubmitter_IsRefused"/>.</summary>
    public static TheoryData<Who, string> WriteCases =>
        [.. Enum.GetValues<Who>().SelectMany(who => Writes.Keys.Select(write => (who, write)))
            .Where(c => !(c.who == Who.Stranger && string.Equals(c.write, "Withdraw", StringComparison.Ordinal)))];

    [HumansTheory]
    [MemberData(nameof(ReadCases))]
    public async Task Read_NotAViewer_Denied(Who who, string read)
    {
        var (reportId, lineId, attachmentId) = await SeedSubmittedReportAsync();
        As(who);

        var act = () => Reads[read](this, reportId, lineId, attachmentId);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansTheory]
    [MemberData(nameof(WriteCases))]
    public async Task Write_NoPartInTheReport_Denied(Who who, string write)
    {
        var (reportId, lineId, attachmentId) = await SeedSubmittedReportAsync();
        As(who);

        var act = () => Writes[write](this, reportId, lineId, attachmentId);

        await act.Should().ThrowAsync<AccessDeniedException>();
        (await _expenseRepo.GetByIdAsync(reportId))!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansFact]
    public async Task WithdrawAsync_NotTheSubmitter_IsRefused()
    {
        var (reportId, _, _) = await SeedSubmittedReportAsync();
        As(Who.Stranger);

        var result = await _sut.WithdrawAsync(reportId);

        result.Succeeded.Should().BeFalse();
        (await _expenseRepo.GetByIdAsync(reportId))!.Status.Should().Be(ExpenseReportStatus.Submitted);
    }

    [HumansFact]
    public async Task GetVisibleReviewQueueAsync_Stranger_ListsNothing()
    {
        await SeedSubmittedReportAsync();
        As(Who.Stranger);

        (await _sut.GetVisibleReviewQueueAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetAsync_Submitter_GetsWholeReport()
    {
        var submitter = Guid.NewGuid();
        var (reportId, _, _) = await SeedSubmittedReportAsync(submitter);
        await MarkPushedAsync(reportId);
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        var report = await _sut.As(Caller, submitter).GetAsync(reportId);

        report!.PayeeName.Should().Be("Ana Torres");
        report.HoldedContactId.Should().Be("c-ana");
        report.HoldedSupplierAccountNum.Should().Be(40000060);
        report.HoldedDocIds.Should().Equal("d-1");
    }

    [HumansFact]
    public async Task GetHoldedTimelineAsync_Submitter_GetsPushState()
    {
        var submitter = Guid.NewGuid();
        var (reportId, _, _) = await SeedSubmittedReportAsync(submitter);
        await MarkPushedAsync(reportId);
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        var timeline = await _sut.As(Caller, submitter).GetHoldedTimelineAsync(reportId);

        timeline!.RegisteredInHolded.Should().BeTrue();
        timeline.SyncState.Should().Be(ExpenseHoldedSyncState.NotQueued);
    }

    [HumansFact]
    public async Task GetVisibleReviewQueueAsync_Coordinator_ListsActiveYearOnly()
    {
        var me = Guid.NewGuid();
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        var (year, category) = SetupActiveYear();
        SetupCoordinatorAuthz(category.Id, category.TeamId!.Value, me);
        var oldCategoryId = Guid.NewGuid();
        SetupCoordinatorAuthz(oldCategoryId, category.TeamId.Value, me);
        var managed = MakeGrant();
        PutGrant(managed);
        ManageGrant(me, managed);
        var unmanaged = MakeGrant();
        PutGrant(unmanaged);

        var own = await SeedQueuedAsync(me, Guid.NewGuid(), year.Id);
        var current = await SeedQueuedAsync(Guid.NewGuid(), category.Id, year.Id);
        await SeedQueuedAsync(Guid.NewGuid(), oldCategoryId, Guid.NewGuid());
        await SeedQueuedAsync(Guid.NewGuid(), Guid.NewGuid(), year.Id);
        var onManaged = Guid.NewGuid();
        await SeedGrantReportAsync(onManaged, Guid.NewGuid(), managed.Id, ExpenseReportStatus.Submitted);
        await SeedGrantReportAsync(Guid.NewGuid(), Guid.NewGuid(), unmanaged.Id, ExpenseReportStatus.Submitted);

        var queue = await _sut.As(Caller, me).GetVisibleReviewQueueAsync();

        queue.Select(r => r.Id).Should().BeEquivalentTo([own, current, onManaged]);
    }

    [HumansFact]
    public async Task GetVisibleReviewQueueAsync_FinanceAdmin_ListsEveryCandidate()
    {
        var (first, _, _) = await SeedSubmittedReportAsync();
        await MarkPushedAsync(first);
        var second = await SeedQueuedAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var queue = await _sut.As(Caller, AsFinanceAdmin()).GetVisibleReviewQueueAsync();

        queue.Select(r => r.Id).Should().BeEquivalentTo([first, second]);
        queue.Single(r => r.Id == first).HoldedContactId.Should().Be("c-ana");
    }

    private void As(Who who)
    {
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        _ = who switch
        {
            Who.Anonymous => Caller.AsNobody(),
            Who.Stranger => Caller.AsUser(Guid.NewGuid()),
            _ => Caller.AsSystem("TestJob"),
        };
    }

    private Guid AsFinanceAdmin()
    {
        var id = Guid.NewGuid();
        _callerRoles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        _callerRoles.HasActiveRoleAsync(id, FinanceRoles.FinanceAdmin, Arg.Any<CancellationToken>()).Returns(true);
        return id;
    }

    /// <summary>Submitted in the active year's category, one line carrying a file.</summary>
    private async Task<(Guid ReportId, Guid LineId, Guid AttachmentId)> SeedSubmittedReportAsync(Guid? submitter = null)
    {
        var owner = submitter ?? Guid.NewGuid();
        var (reportId, _, _, lines) = await SeedDeclineReportAsync(ExpenseReportStatus.Submitted, owner, null, 0, 10m);
        var attachment = MakeAttachment(owner);
        await _expenseRepo.ReplaceLineAttachmentAsync(reportId, lines[0], attachment);
        await using var ctx = new ExpensesDbContext(_expensesOptions);
        var report = await ctx.ExpenseReports.SingleAsync(r => r.Id == reportId);
        report.PayeeName = "Ana Torres";
        await ctx.SaveChangesAsync();
        return (reportId, lines[0], attachment.Id);
    }

    private async Task<Guid> SeedQueuedAsync(Guid submitter, Guid categoryId, Guid yearId)
    {
        var id = Guid.NewGuid();
        await SeedReportWithStatusAsync(id, submitter, categoryId, yearId, ExpenseReportStatus.Submitted);
        return id;
    }

    private async Task MarkPushedAsync(Guid reportId)
    {
        await using var ctx = new ExpensesDbContext(_expensesOptions);
        var report = await ctx.ExpenseReports.SingleAsync(r => r.Id == reportId);
        report.HoldedContactId = "c-ana";
        report.HoldedSupplierAccountNum = 40000060;
        report.HoldedDocId = "d-1";
        await ctx.SaveChangesAsync();
    }
}
