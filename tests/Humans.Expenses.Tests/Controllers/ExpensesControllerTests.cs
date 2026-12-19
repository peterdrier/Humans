using Humans.Auth.Contracts;
using Humans.Permissions.Contracts;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Budget.Contracts;
using Humans.Base.Constants;
using Humans.Expenses.Authorization;
using Humans.Expenses.Contracts;
using Humans.Expenses.Controllers;
using Humans.Expenses.Models;
using Humans.Expenses.Services;
using Humans.Finance.Contracts;
using Humans.Preapprovals.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ClearExtensions;

namespace Humans.Expenses.Tests.Controllers;

public sealed class ExpensesControllerTests
{
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private static readonly FakeClock TestClock = new(Instant.FromUtc(2026, 5, 10, 12, 0));

    [HumansFact]
    public async Task AddNoReceiptLine_Refused_KeepsTypedValues()
    {
        var reportId = Guid.NewGuid();
        var reports = Substitute.For<IExpenseReportManagement>();
        reports.GetAsync(reportId).Returns(new ExpenseReportDto
        {
            Id = reportId,
            SubmitterUserId = Guid.NewGuid(),
            HoldedAccountNumber = 0,
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = ExpenseReportStatus.Draft,
            PayeeName = "Submitter",
            PayeeIban = "",
            Total = 0,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = [],
        });
        reports.AddNoReceiptLineAsync(reportId, "Taxi", 12.5m, "Driver gave no ticket")
            .Returns(ExpenseMutationResult.Failure("Expenses_Validation_AmountPrecision"));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(),
                Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test")),
        };
        var controller = new ExpensesController(_permissions, Substitute.For<IUserService>(), reports,
            Substitute.For<IExpenseReview>(), Substitute.For<IBudgetService>(), Substitute.For<IFinanceService>(),
            Substitute.For<IPreapprovalService>(), authorization, TestClock, FixedOrgTimeZone.Madrid,
            NullLogger<ExpensesController>.Instance, Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting())
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Substitute.For<ITempDataProvider>()),
        };
        var input = new NoReceiptLineInputModel { Description = "Taxi", Amount = 12.5m, Reason = "Driver gave no ticket" };

        var result = await controller.AddNoReceiptLine(reportId, input);

        var view = result.Should().BeOfType<ViewResult>().Which;
        view.ViewName.Should().Be("NewNoReceiptLine");
        view.Model.Should().BeOfType<ExpenseLineNewViewModel>().Which.NoReceipt.Should().BeSameAs(input);
    }

    [HumansTheory]
    [Xunit.InlineData("Detail", "View")]
    [Xunit.InlineData("EditGet", "Edit")]
    [Xunit.InlineData("EditPost", "Edit")]
    [Xunit.InlineData("NewLine", "Edit")]
    [Xunit.InlineData("AddLine", "Edit")]
    [Xunit.InlineData("LineEdit", "ViewLines")]
    [Xunit.InlineData("LineProofs", "ViewLines")]
    [Xunit.InlineData("UpdateLine", "Edit")]
    [Xunit.InlineData("RemoveLine", "Edit")]
    [Xunit.InlineData("AttachFile", "Edit")]
    [Xunit.InlineData("RemoveAttachment", "Edit")]
    [Xunit.InlineData("Submit", "Submit")]
    [Xunit.InlineData("Withdraw", "Withdraw")]
    [Xunit.InlineData("IbanGet", "SetIban")]
    [Xunit.InlineData("IbanPost", "SetIban")]
    [Xunit.InlineData("Endorse", "Endorse")]
    [Xunit.InlineData("CoordinatorReject", "CoordinatorReject")]
    [Xunit.InlineData("Approve", "Approve")]
    [Xunit.InlineData("Reject", "FinanceReject")]
    [Xunit.InlineData("HoldedRetry", "RequeueHoldedPush")]
    public async Task ReportActions_MissingOrDenied_Stop(
        string action, string expectedOperation)
    {
        var actorId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        var reports = Substitute.For<IExpenseReportManagement>();
        var review = Substitute.For<IExpenseReview>();
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(),
                Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Failed());
        var controller = new ExpensesController(_permissions, users, reports, review,
            Substitute.For<IBudgetService>(), Substitute.For<IFinanceService>(),
            Substitute.For<IPreapprovalService>(), authorization, TestClock, FixedOrgTimeZone.Madrid,
            NullLogger<ExpensesController>.Instance, Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
                },
            },
        };

        // A missing report must not reach authorization or any mutation.
        (await InvokeAsync(controller, action, reportId)).Should().BeOfType<NotFoundResult>();
        authorization.ReceivedCalls().Should().BeEmpty();

        // A report the caller may not view answers as a miss, so its existence does not leak.
        reports.GetAsync(reportId).Returns<ExpenseReportDto?>(_ => throw new AccessDeniedException("denied"));
        (await InvokeAsync(controller, action, reportId)).Should().BeOfType<NotFoundResult>();
        authorization.ReceivedCalls().Should().BeEmpty();
        reports.ClearSubstitute(ClearOptions.ReturnValues | ClearOptions.ReceivedCalls);
        reports.GetAsync(reportId).Returns(new ExpenseReportDto
        {
            Id = reportId,
            SubmitterUserId = Guid.NewGuid(),
            HoldedAccountNumber = 0,
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = ExpenseReportStatus.Draft,
            PayeeName = "Submitter",
            PayeeIban = "",
            Total = 0,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = [],
        });

        (await InvokeAsync(controller, action, reportId)).Should().BeOfType<ForbidResult>();
        reports.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(IExpenseReportManagement.GetAsync));
        review.ReceivedCalls().Should().BeEmpty();
        var operations = authorization.ReceivedCalls()
            .SelectMany(call => call.GetArguments().OfType<IEnumerable<IAuthorizationRequirement>>()
                .SelectMany(requirements => requirements))
            .OfType<ExpenseReportOperationRequirement>()
            .Select(requirement => requirement.Operation.ToString()).ToList();
        operations.Should().Contain(expectedOperation);
    }

    [HumansFact]
    public async Task Detail_LoadError_RedirectsWithError()
    {
        var actorId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var reports = Substitute.For<IExpenseReportManagement>();
        reports.GetAsync(reportId).Returns<ExpenseReportDto?>(_ => throw new InvalidOperationException("database down"));
        var localizer = Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting();
        localizer["Expenses_Flash_LoadReportFailed"].Returns(new LocalizedString("Expenses_Flash_LoadReportFailed", "Failed"));
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
        };
        var controller = new ExpensesController(_permissions, Substitute.For<IUserService>(), reports,
            Substitute.For<IExpenseReview>(), Substitute.For<IBudgetService>(), Substitute.For<IFinanceService>(),
            Substitute.For<IPreapprovalService>(), Substitute.For<IAuthorizationService>(), TestClock,
            FixedOrgTimeZone.Madrid, NullLogger<ExpensesController>.Instance, localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Substitute.For<ITempDataProvider>()),
        };

        var result = await controller.Detail(reportId);

        result.Should().BeOfType<RedirectToActionResult>().Which.ActionName.Should().Be(nameof(ExpensesController.Index));
        controller.TempData[TempDataKeys.ErrorMessage].Should().Be("Failed");
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft, true, false)]
    [Xunit.InlineData(ExpenseReportStatus.Submitted, true, true)]
    [Xunit.InlineData(ExpenseReportStatus.CoordinatorEndorsed, true, true)]
    [Xunit.InlineData(ExpenseReportStatus.Approved, true, false)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn, true, false)]
    [Xunit.InlineData(ExpenseReportStatus.Submitted, false, false)]
    [Xunit.InlineData(ExpenseReportStatus.Approved, false, false)]
    public async Task Withdraw_UsesResourcePolicyBeforeMutation(
        ExpenseReportStatus status, bool isSubmitter, bool allowed)
    {
        var actorId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actorId }, [], [], null));
        var report = new ExpenseReportDto
        {
            Id = reportId,
            SubmitterUserId = isSubmitter ? actorId : Guid.NewGuid(),
            HoldedAccountNumber = 0,
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = status,
            PayeeName = "Submitter",
            PayeeIban = "",
            Total = 0,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = [],
        };
        var reports = Substitute.For<IExpenseReportManagement>();
        var review = Substitute.For<IExpenseReview>();
        reports.GetAsync(reportId).Returns(report);
        reports.WithdrawAsync(reportId).Returns(ExpenseMutationResult.Success);
        var roles = Substitute.For<ISystemRoleService>();
        roles.HasActiveRoleAsync(actorId, FinanceRoles.FinanceAdmin, Arg.Any<CancellationToken>()).Returns(true);
        var handler = new ExpenseReportAuthorizationHandler(new ExpenseCaller(
            new FakeCurrentUserContext().AsUser(actorId), users, roles, Substitute.For<IBudgetService>(),
            Substitute.For<IPermissionService>(), Substitute.For<IPreapprovalService>()));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), report,
                Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(async call =>
            {
                var context = new AuthorizationHandlerContext(
                    call.Arg<IEnumerable<IAuthorizationRequirement>>(), call.Arg<ClaimsPrincipal>(), report);
                await handler.HandleAsync(context);
                return context.HasSucceeded ? AuthorizationResult.Success() : AuthorizationResult.Failed();
            });
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, actorId.ToString()),
                new Claim(ClaimTypes.Role, FinanceRoles.FinanceAdmin)], "test")),
        };
        var localizer = Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var controller = new ExpensesController(_permissions, users, reports, review, Substitute.For<IBudgetService>(),
            Substitute.For<IFinanceService>(), Substitute.For<IPreapprovalService>(), authorization,
            TestClock, FixedOrgTimeZone.Madrid, NullLogger<ExpensesController>.Instance, localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
        };

        var result = await controller.Withdraw(reportId);

        if (allowed)
        {
            result.Should().BeOfType<RedirectToActionResult>();
            await reports.Received(1).WithdrawAsync(reportId);
        }
        else
        {
            result.Should().BeOfType<ForbidResult>();
            await reports.DidNotReceive().WithdrawAsync(reportId);
        }
    }

    [HumansTheory]
    [Xunit.InlineData(true, false, "Expenses_Iban_Saved", "IBAN guardado.")]
    [Xunit.InlineData(false, true, "Expenses_Iban_InvalidFormat", "Formato de IBAN no válido.")]
    [Xunit.InlineData(false, false, "Expenses_Iban_SaveFailed", "No se pudo guardar el IBAN.")]
    public async Task IbanPost_Messages_AreLocalized(
        bool succeeded, bool validationError, string messageKey, string translated)
    {
        var actorId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actorId }, [], [], null));
        var reports = Substitute.For<IExpenseReportManagement>();
        var review = Substitute.For<IExpenseReview>();
        reports.GetAsync(reportId).Returns(new ExpenseReportDto
        {
            Id = reportId,
            SubmitterUserId = actorId,
            HoldedAccountNumber = 0,
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = ExpenseReportStatus.Draft,
            PayeeName = "Submitter",
            PayeeIban = "",
            Total = 0,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = [],
        });
        reports.SaveSubmitterIbanAsync(reportId, Arg.Any<string?>())
            .Returns(new ExpenseIbanSaveResult(succeeded, validationError, messageKey));
        var localizer = Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting();
        localizer[messageKey].Returns(new LocalizedString(messageKey, translated));
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
        };
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var controller = new ExpensesController(_permissions, users, reports, review,
            Substitute.For<IBudgetService>(), Substitute.For<IFinanceService>(),
            Substitute.For<IPreapprovalService>(), authorization, TestClock, FixedOrgTimeZone.Madrid,
            NullLogger<ExpensesController>.Instance, localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Substitute.For<ITempDataProvider>()),
        };

        var result = await controller.Iban(reportId, new ExpenseIbanViewModel());

        if (succeeded)
        {
            result.Should().BeOfType<RedirectToActionResult>();
            controller.TempData[TempDataKeys.SuccessMessage].Should().Be(translated);
        }
        else
        {
            result.Should().BeOfType<ViewResult>();
            if (validationError)
                controller.ModelState[nameof(ExpenseIbanViewModel.Iban)]!.Errors.Should()
                    .ContainSingle().Which.ErrorMessage.Should().Be(translated);
            else
                controller.TempData[TempDataKeys.ErrorMessage].Should().Be(translated);
        }
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Iban_AnotherMembersMissingProfileStillProducesOnBehalfGuidance(bool post)
    {
        var actorId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actorId }, [], [], null));
        var reports = Substitute.For<IExpenseReportManagement>();
        var review = Substitute.For<IExpenseReview>();
        reports.GetAsync(reportId, Arg.Any<CancellationToken>()).Returns(new ExpenseReportDto
        {
            Id = reportId,
            SubmitterUserId = memberId,
            HoldedAccountNumber = 0,
            BudgetCategoryId = null,
            BudgetYearId = null,
            Status = ExpenseReportStatus.Draft,
            PayeeName = "",
            PayeeIban = "",
            Total = 0,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = [],
        });
        const string messageKey = "Expenses_Iban_InvalidFormat";
        reports.SaveSubmitterIbanAsync(reportId, Arg.Any<string?>())
            .Returns(new ExpenseIbanSaveResult(false, true, messageKey));
        var localizer = Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting();
        localizer[messageKey].Returns(new LocalizedString(messageKey, "Invalid IBAN"));
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<IEnumerable<IAuthorizationRequirement>>())
            .Returns(AuthorizationResult.Success());
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
        };
        var controller = new ExpensesController(_permissions, users, reports, review, Substitute.For<IBudgetService>(),
            Substitute.For<IFinanceService>(), Substitute.For<IPreapprovalService>(),
            authorization, TestClock, FixedOrgTimeZone.Madrid, NullLogger<ExpensesController>.Instance, localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
        };

        var result = post ? await controller.Iban(reportId, new ExpenseIbanViewModel { OnBehalfOfUserId = actorId })
            : await controller.Iban(reportId);

        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<ExpenseIbanViewModel>().Which;
        model.OnBehalfOfUserId.Should().Be(memberId);
        await users.DidNotReceive().GetUserInfoAsync(memberId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Index_CanSignOff_ShowsReviewLink()
    {
        // A child-team coordinator holds no department, yet can endorse; the link must follow.
        var actorId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>()).Returns(
            UserInfo.Create(new User { Id = actorId }, [], [], null));
        var reports = Substitute.For<IExpenseReportManagement>();
        var review = Substitute.For<IExpenseReview>();
        reports.GetForSubmitterAsync(actorId, Arg.Any<CancellationToken>()).Returns([]);
        review.GetCoordinatorQueueAsync(Arg.Any<CancellationToken>()).Returns([new ExpenseReportDto
        {
            Id = Guid.NewGuid(),
            SubmitterUserId = Guid.NewGuid(),
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            HoldedAccountNumber = 0,
            Status = ExpenseReportStatus.Submitted,
            PayeeName = "Submitter",
            PayeeIban = "",
            Total = 0,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = [],
        }]);
        var budget = Substitute.For<IBudgetService>();
        _permissions.GetOwnersAsync(ExpensesPermissions.Endorse, Arg.Any<CancellationToken>()).Returns([]);
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
        };
        var controller = new ExpensesController(_permissions, users, reports, review, budget,
            Substitute.For<IFinanceService>(), Substitute.For<IPreapprovalService>(),
            Substitute.For<IAuthorizationService>(), TestClock, FixedOrgTimeZone.Madrid,
            NullLogger<ExpensesController>.Instance, Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting())
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Substitute.For<ITempDataProvider>()),
        };

        var result = await controller.Index();

        result.Should().BeOfType<ViewResult>()
            .Which.Model.Should().BeOfType<ExpensesIndexViewModel>()
            .Which.IsCoordinator.Should().BeTrue();
    }

    [HumansFact]
    public async Task Index_LabelsLegacyReportsFromTheirBookedYear()
    {
        var actorId = Guid.NewGuid();
        var yearId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actorId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actorId }, [], [], null));
        var first = new ExpenseReportDto
        {
            Id = Guid.NewGuid(),
            SubmitterUserId = actorId,
            BudgetYearId = yearId,
            BudgetCategoryId = categoryId,
            HoldedAccountNumber = 0,
            Status = ExpenseReportStatus.Approved,
            PayeeName = "Submitter",
            PayeeIban = "",
            Total = 10,
            CreatedAt = default,
            UpdatedAt = default,
            Lines = [],
        };
        var second = first with { Id = Guid.NewGuid() };
        var reports = Substitute.For<IExpenseReportManagement>();
        var review = Substitute.For<IExpenseReview>();
        reports.GetForSubmitterAsync(actorId, Arg.Any<CancellationToken>()).Returns([first, second]);
        review.GetCoordinatorQueueAsync(Arg.Any<CancellationToken>()).Returns([]);
        var budget = Substitute.For<IBudgetService>();
        budget.GetActiveYearAsync(Arg.Any<CancellationToken>())
            .Returns(new BudgetYearDetail(Guid.NewGuid(), "2026", "Current", BudgetYearStatus.Active, false, []));
        budget.GetYearByIdAsync(yearId, Arg.Any<CancellationToken>()).Returns(new BudgetYearDetail(yearId, "2025", "Old", BudgetYearStatus.Closed, false,
            [new BudgetGroupDetail(groupId, yearId, "Old group", 0, false, false, false, null,
                [new BudgetCategoryDetail(categoryId, "Old category", 0, ExpenditureType.OpEx, null, 0, [])])]));
        _permissions.GetOwnersAsync(ExpensesPermissions.Endorse, Arg.Any<CancellationToken>()).Returns([]);
        var localizer = Substitute.For<IStringLocalizer<ExpensesResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test")),
        };
        var controller = new ExpensesController(_permissions, users, reports, review, budget,
            Substitute.For<IFinanceService>(), Substitute.For<IPreapprovalService>(),
            Substitute.For<IAuthorizationService>(), TestClock, FixedOrgTimeZone.Madrid,
            NullLogger<ExpensesController>.Instance, localizer)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, Substitute.For<ITempDataProvider>()),
        };

        var result = await controller.Index();

        var model = result.Should().BeOfType<ViewResult>().Which.Model.Should().BeOfType<ExpensesIndexViewModel>().Which;
        model.BookingLabels[first.Id].Should().Be("Old group / Old category");
        model.BookingLabels[second.Id].Should().Be("Old group / Old category");
        await budget.Received(1).GetYearByIdAsync(yearId, Arg.Any<CancellationToken>());
        await _permissions.Received(1).GetOwnersAsync(ExpensesPermissions.Endorse, Arg.Any<CancellationToken>());
    }

    private static Task<IActionResult> InvokeAsync(ExpensesController controller, string action, Guid id) =>
        action switch
        {
            "Detail" => controller.Detail(id),
            "EditGet" => controller.Edit(id),
            "EditPost" => controller.Edit(id, new ExpenseEditViewModel()),
            "NewLine" => controller.NewLine(id),
            "AddLine" => controller.AddLine(id, new AddLineInputModel(), null),
            "LineEdit" => controller.LineEdit(id, Guid.NewGuid()),
            "LineProofs" => controller.LineProofs(id, Guid.NewGuid()),
            "UpdateLine" => controller.UpdateLine(id, new EditLineInputModel()),
            "RemoveLine" => controller.RemoveLine(id, Guid.NewGuid()),
            "AttachFile" => controller.AttachFile(id, Guid.NewGuid(), null),
            "RemoveAttachment" => controller.RemoveAttachment(id, Guid.NewGuid()),
            "Submit" => controller.Submit(id),
            "Withdraw" => controller.Withdraw(id),
            "IbanGet" => controller.Iban(id),
            "IbanPost" => controller.Iban(id, new ExpenseIbanViewModel()),
            "Endorse" => controller.Endorse(id, new EndorseInputModel()),
            "CoordinatorReject" => controller.CoordinatorReject(id, new ReasonInputModel()),
            "Approve" => controller.Approve(id, new ApproveInputModel()),
            "Reject" => controller.Reject(id, new ReasonInputModel()),
            "HoldedRetry" => controller.HoldedRetry(id),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
}
