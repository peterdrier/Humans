using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Finance.Contracts;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Expenses.Contracts;
using Humans.Budget.Contracts;
using Humans.Base.Constants;
using Humans.Expenses.Authorization;
using Humans.Expenses.Services;
using Humans.Auth.Contracts;
using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Humans.Preapprovals.Contracts;
using Microsoft.AspNetCore.Authorization;
using NSubstitute;
using NodaTime;

namespace Humans.Expenses.Tests.Authorization;

public sealed class ExpenseReportAuthorizationHandlerTests
{
    private readonly IBudgetService _budgetService = Substitute.For<IBudgetService>();
    private readonly IPermissionLookup _permissions = Substitute.For<IPermissionLookup>();
    private readonly IPreapprovalService _preapprovals = Substitute.For<IPreapprovalService>();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly ExpenseReportAuthorizationHandler _handler;

    private static readonly Guid SubmitterId = Guid.NewGuid();
    private static readonly Guid CoordinatorId = Guid.NewGuid();
    private static readonly Guid OtherCoordinatorId = Guid.NewGuid();
    private static readonly Guid RandomUserId = Guid.NewGuid();
    private static readonly Guid CategoryId = Guid.NewGuid();
    private static readonly Guid TeamId = Guid.NewGuid();
    private static readonly Guid OtherTeamId = Guid.NewGuid();

    public ExpenseReportAuthorizationHandlerTests()
    {
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(call => UserFixtures.MakeUserInfo(call.Arg<Guid>()));
        var permissionService = Substitute.For<IPermissionService>();
        permissionService.HasAsync(Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(call => _permissions.HoldsAsync(
                _caller.RequireUserId(), call.ArgAt<string>(0), call.ArgAt<Owner>(1), call.ArgAt<CancellationToken>(2)));
        _handler = new ExpenseReportAuthorizationHandler(
            new ExpenseCaller(_caller, users, _roles, _budgetService, permissionService, _preapprovals));

        // Category is linked to TeamId
        _budgetService.GetCategoryByIdAsync(CategoryId, Arg.Any<CancellationToken>())
            .Returns(CreateCategorySnapshot(CategoryId, TeamId));

        _permissions.HoldsAsync(Arg.Any<Guid>(), ExpensesPermissions.Endorse, Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(call => (call.ArgAt<Guid>(0), call.ArgAt<Owner>(2).Id) == (CoordinatorId, TeamId)
                             || (call.ArgAt<Guid>(0), call.ArgAt<Owner>(2).Id) == (OtherCoordinatorId, OtherTeamId));
    }

    [HumansFact]
    public async Task UnrelatedMember_CannotSubmit_AnotherMembersDraft()
    {
        var allowed = await EvaluateAsync(CreateUser(RandomUserId),
            MakeReport(SubmitterId, ExpenseReportStatus.Draft), ExpenseReportOperation.Submit);

        allowed.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submitter_CanView_OwnReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.View);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Submitter_CanEdit_OwnDraftReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Draft);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Edit);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Submitter_CannotEdit_OwnSubmittedReport()
    {
        // Lines are frozen at submission.
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Edit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submitter_CannotEdit_ApprovedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Approved);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Edit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submitter_CanSubmit_OwnDraftReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Draft);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Submit);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Submitter_CannotSubmit_AlreadySubmittedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Submit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submitter_CanWithdraw_SubmittedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Withdraw);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Submitter_CanWithdraw_CoordinatorEndorsedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.CoordinatorEndorsed);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Withdraw);
        result.Should().BeTrue();
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task Submitter_CannotWithdraw_OutsideThePendingWindow(ExpenseReportStatus status)
    {
        // Approval queues the Holded push, so an Approved report is past withdrawing.
        var report = MakeReport(SubmitterId, status);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Withdraw);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submitter_CannotApprove_OwnReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Approve);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Submitter_CannotEndorse_OwnReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.Endorse);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Coordinator_CanView_ReportInTheirCategory()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.View);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Coordinator_CanEndorse_SubmittedReportInTheirCategory()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Endorse);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Coordinator_CannotEndorse_ReportOutsideTheBudget()
    {
        // No budget category means no coordinator route, so the endorse and reject levers stay off.
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted) with { BudgetCategoryId = null, BudgetYearId = null };
        (await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Endorse)).Should().BeFalse();
        (await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.CoordinatorReject)).Should().BeFalse();
        (await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.View)).Should().BeFalse();
    }

    [HumansFact]
    public async Task Coordinator_CanCoordinatorReject_SubmittedReportInTheirCategory()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.CoordinatorReject);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Coordinator_CannotEndorse_DraftReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Draft);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Endorse);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Coordinator_CannotEndorse_AlreadyEndorsedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.CoordinatorEndorsed);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Endorse);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Coordinator_CannotApprove_SubmittedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Approve);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Coordinator_CannotEdit_AnyReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Edit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task OtherCoordinator_CannotView_ReportNotInTheirCategory()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(OtherCoordinatorId), report, ExpenseReportOperation.View);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task OtherCoordinator_CannotEndorse_ReportNotInTheirCategory()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(OtherCoordinatorId), report, ExpenseReportOperation.Endorse);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task FinanceAdmin_CanView_AnyReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.View);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task FinanceAdmin_CanApprove_SubmittedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.Approve);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task FinanceAdmin_CanFinanceReject_SubmittedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.FinanceReject);
        result.Should().BeTrue();
    }

    [HumansTheory]
    [Xunit.InlineData("Approve", ExpenseReportStatus.CoordinatorEndorsed, true)]
    [Xunit.InlineData("FinanceReject", ExpenseReportStatus.CoordinatorEndorsed, true)]
    [Xunit.InlineData("Approve", ExpenseReportStatus.Draft, false)]
    [Xunit.InlineData("Approve", ExpenseReportStatus.Approved, false)]
    [Xunit.InlineData("Approve", ExpenseReportStatus.Withdrawn, false)]
    [Xunit.InlineData("FinanceReject", ExpenseReportStatus.Draft, false)]
    [Xunit.InlineData("FinanceReject", ExpenseReportStatus.Approved, false)]
    [Xunit.InlineData("FinanceReject", ExpenseReportStatus.Withdrawn, false)]
    public async Task FinanceAdmin_FinanceDecision_OnlyWhileReportAwaitsOne(
        string operationName, ExpenseReportStatus status, bool expected)
    {
        var op = Enum.Parse<ExpenseReportOperation>(operationName);
        var report = MakeReport(SubmitterId, status);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, op);
        result.Should().Be(expected);
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.Submitted)]
    [Xunit.InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    public async Task FinanceAdmin_CanEdit_ReportStillOpenToCorrection(ExpenseReportStatus status)
    {
        var report = MakeReport(SubmitterId, status);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.Edit);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Submitter_SubmitterPages_OpenAtEveryStatus()
    {
        foreach (var op in SubmitterPages)
            foreach (var status in Enum.GetValues<ExpenseReportStatus>())
                (await EvaluateAsync(CreateUser(SubmitterId), MakeReport(SubmitterId, status), op))
                    .Should().BeTrue($"the submitter keeps {op} on a {status} report");
    }

    [HumansFact]
    public async Task FinanceAdmin_SubmitterPages_FollowEdit()
    {
        var admin = CreateUserWithRole(FinanceRoles.FinanceAdmin);
        foreach (var op in SubmitterPages)
            foreach (var status in Enum.GetValues<ExpenseReportStatus>())
            {
                var report = MakeReport(SubmitterId, status);
                (await EvaluateAsync(admin, report, op))
                    .Should().Be(await EvaluateAsync(admin, report, ExpenseReportOperation.Edit), $"{op} on a {status} report");
            }
    }

    [HumansFact]
    public async Task Coordinator_SubmitterPages_Refused()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        foreach (var op in SubmitterPages)
            (await EvaluateAsync(CreateUser(CoordinatorId), report, op)).Should().BeFalse($"{op}");
    }

    private static readonly ExpenseReportOperation[] SubmitterPages =
        [ExpenseReportOperation.SetIban, ExpenseReportOperation.ViewLines];

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task FinanceAdmin_CannotEdit_ClosedReport(ExpenseReportStatus status)
    {
        var report = MakeReport(SubmitterId, status);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.Edit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task FinanceAdmin_CanSubmit_DraftOnBehalf()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Draft);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.Submit);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task FinanceAdmin_CannotSubmit_AlreadySubmittedReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.Submit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task RandomUser_CannotEdit_SomeoneElsesReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Draft);
        var result = await EvaluateAsync(CreateUser(RandomUserId), report, ExpenseReportOperation.Edit);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task FinanceAdmin_CanEndorse_SubmittedReport()
    {
        // FinanceAdmin has all coordinator capabilities, including Endorse (gated to Submitted).
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.Endorse);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Admin_CanView_AnyReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Draft);
        var result = await EvaluateAsync(CreateUserWithRole(RoleNames.Admin), report, ExpenseReportOperation.View);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Admin_CanApprove_AnyReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUserWithRole(RoleNames.Admin), report, ExpenseReportOperation.Approve);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task Admin_CanEdit_SomeoneElsesDraft()
    {
        // Admin carries the finance-admin capabilities, so it files and fixes on behalf too.
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Draft);
        var adminId = Guid.NewGuid();
        var result = await EvaluateAsync(CreateUserInRole(RoleNames.Admin, adminId), report, ExpenseReportOperation.Edit);
        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task RandomUser_CannotView_AnyReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(RandomUserId), report, ExpenseReportOperation.View);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task RandomUser_CannotApprove_AnyReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(RandomUserId), report, ExpenseReportOperation.Approve);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Unauthenticated_CannotView_AnyReport()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var unauthenticated = new ClaimsPrincipal(new ClaimsIdentity());
        var result = await EvaluateAsync(unauthenticated, report, ExpenseReportOperation.View);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task CoordinatorCheck_DeniedWhen_CategoryHasNoTeam()
    {
        // Category without a team — coordinator access is not possible
        _budgetService.GetCategoryByIdAsync(CategoryId, Arg.Any<CancellationToken>())
            .Returns(CreateCategorySnapshot(CategoryId, null));

        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        var result = await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Endorse);
        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task Coordinator_CanDeclineLine_OnSubmittedReportInTheirCategory()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        (await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.DeclineLine)).Should().BeTrue();
    }

    [HumansFact]
    public async Task Coordinator_CannotDeclineLine_OnceTheReportIsEndorsed()
    {
        // The coordinator holds Endorse only while Submitted; DeclineLine follows it.
        var report = MakeReport(SubmitterId, ExpenseReportStatus.CoordinatorEndorsed);
        (await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.DeclineLine)).Should().BeFalse();
    }

    [HumansFact]
    public async Task Coordinator_CannotDeclineLine_InAnotherCategory()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        (await EvaluateAsync(CreateUser(OtherCoordinatorId), report, ExpenseReportOperation.DeclineLine)).Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Submitted)]
    [Xunit.InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    public async Task DeclineLine_FinanceAdminAwaitingDecision_IsAllowed(ExpenseReportStatus status)
    {
        var report = MakeReport(SubmitterId, status);
        (await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.DeclineLine)).Should().BeTrue();
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.Approved)]
    [Xunit.InlineData(ExpenseReportStatus.Withdrawn)]
    public async Task FinanceAdmin_CannotDeclineLine_OutsideTheDecisionWindow(ExpenseReportStatus status)
    {
        var report = MakeReport(SubmitterId, status);
        (await EvaluateAsync(CreateUserWithRole(FinanceRoles.FinanceAdmin), report, ExpenseReportOperation.DeclineLine)).Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData(ExpenseReportStatus.Draft)]
    [Xunit.InlineData(ExpenseReportStatus.Submitted)]
    [Xunit.InlineData(ExpenseReportStatus.CoordinatorEndorsed)]
    public async Task Submitter_CannotDeclineLine_OnTheirOwnReport(ExpenseReportStatus status)
    {
        var report = MakeReport(SubmitterId, status);
        (await EvaluateAsync(CreateUser(SubmitterId), report, ExpenseReportOperation.DeclineLine)).Should().BeFalse();
    }

    [HumansFact]
    public async Task RandomMember_CannotDeclineLine()
    {
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted);
        (await EvaluateAsync(CreateUser(RandomUserId), report, ExpenseReportOperation.DeclineLine)).Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData("View", ExpenseReportStatus.Approved, true)]
    [Xunit.InlineData("Endorse", ExpenseReportStatus.Submitted, true)]
    [Xunit.InlineData("CoordinatorReject", ExpenseReportStatus.Submitted, true)]
    [Xunit.InlineData("DeclineLine", ExpenseReportStatus.Submitted, true)]
    [Xunit.InlineData("Endorse", ExpenseReportStatus.CoordinatorEndorsed, false)]
    [Xunit.InlineData("DeclineLine", ExpenseReportStatus.CoordinatorEndorsed, false)]
    [Xunit.InlineData("Approve", ExpenseReportStatus.Submitted, false)]
    [Xunit.InlineData("Edit", ExpenseReportStatus.Submitted, false)]
    public async Task Review_OwnProgramManager_IsFirstReviewer(
        string operationName, ExpenseReportStatus status, bool expected)
    {
        var operation = Enum.Parse<ExpenseReportOperation>(operationName);
        var grantId = Guid.NewGuid();
        var manager = Guid.NewGuid();
        StubManagedGrant(grantId, manager);
        var report = MakeReport(SubmitterId, status) with { BudgetCategoryId = null, BudgetYearId = null, PreapprovalGrantId = grantId };

        (await EvaluateAsync(CreateUser(manager), report, operation)).Should().Be(expected);
    }

    [HumansFact]
    public async Task Review_OtherProgramManager_IsDenied()
    {
        var otherManager = Guid.NewGuid();
        StubManagedGrant(Guid.NewGuid(), otherManager);
        var report = MakeReport(SubmitterId, ExpenseReportStatus.Submitted) with { PreapprovalGrantId = Guid.NewGuid() };

        (await EvaluateAsync(CreateUser(otherManager), report, ExpenseReportOperation.View)).Should().BeFalse();
        (await EvaluateAsync(CreateUser(otherManager), report, ExpenseReportOperation.Endorse)).Should().BeFalse();
        (await EvaluateAsync(CreateUser(CoordinatorId), report, ExpenseReportOperation.Endorse)).Should().BeFalse();
    }

    private async Task<bool> EvaluateAsync(
        ClaimsPrincipal user,
        ExpenseReportDto resource,
        ExpenseReportOperation op)
    {
        // The rules read the caller and their roles, not the principal's claims.
        if (user.GetUserId() is not { } userId)
        {
            _caller.AsNobody();
            return await HandleAsync(user, resource, op);
        }
        _caller.AsUser(userId);
        _roles.IsUserAdminAsync(userId, Arg.Any<CancellationToken>()).Returns(user.IsInRole(RoleNames.Admin));
        _roles.HasActiveRoleAsync(userId, FinanceRoles.FinanceAdmin, Arg.Any<CancellationToken>())
            .Returns(user.IsInRole(FinanceRoles.FinanceAdmin));
        return await HandleAsync(user, resource, op);
    }

    private async Task<bool> HandleAsync(ClaimsPrincipal user, ExpenseReportDto resource, ExpenseReportOperation op)
    {
        var requirement = new ExpenseReportOperationRequirement(op);
        var context = new AuthorizationHandlerContext([requirement], user, resource);
        await _handler.HandleAsync(context);
        return context.HasSucceeded;
    }

    private static ExpenseReportDto MakeReport(Guid submitterId, ExpenseReportStatus status)
    {
        return new ExpenseReportDto
        {
            Id = Guid.NewGuid(),
            SubmitterUserId = submitterId,
            HoldedAccountNumber = 0,
            BudgetCategoryId = CategoryId,
            BudgetYearId = Guid.NewGuid(),
            Status = status,
            PayeeName = "Test Payee",
            PayeeIban = "ES9121000418450200051332",
            Total = 100m,
            CreatedAt = Instant.MinValue,
            UpdatedAt = Instant.MinValue,
            Lines = [],
        };
    }

    private static BudgetCategorySnapshot CreateCategorySnapshot(Guid categoryId, Guid? teamId) =>
        new(
            categoryId,
            Guid.NewGuid(),
            "Category",
            0m,
            default,
            teamId,
            0,
            null,
            []);

    private static ClaimsPrincipal CreateUser(Guid userId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Name, "user@example.com"),
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static ClaimsPrincipal CreateUserWithRole(string role)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new(ClaimTypes.Name, "admin@example.com"),
            new(ClaimTypes.Role, role),
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static ClaimsPrincipal CreateUserInRole(string role, Guid userId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Name, "admin@example.com"),
            new(ClaimTypes.Role, role),
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static GrantOption ManagedGrant(Guid grantId, Guid manager) => new(
        grantId, Guid.NewGuid(), [manager], "Program", null, 100m, 62900500, "acc-grant",
        new LocalDate(2026, 12, 31), GrantStatus.Claimed, false);

    private void StubManagedGrant(Guid grantId, Guid manager) =>
        _preapprovals.GetGrantsAsync(Arg.Any<CancellationToken>())
            .Returns([ManagedGrant(grantId, manager)]);
}
