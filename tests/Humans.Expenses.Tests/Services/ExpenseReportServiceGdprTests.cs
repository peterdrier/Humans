using AwesomeAssertions;
using AwesomeAssertions.Execution;
using System.Text.Json;
using Humans.Expenses.Contracts;
using Humans.Base.Interfaces;
using Humans.Audit.Contracts;
using Humans.Budget.Contracts;
using Humans.Finance.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Holded.Contracts;
using Humans.Expenses.Data;
using Humans.Expenses.Services;
using Humans.Expenses.Services.Dtos;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Humans.Users.Contracts;

namespace Humans.Expenses.Tests.Services;

public class ExpenseReportServiceGdprTests
{
    private static readonly Instant FakeNow = Instant.FromUtc(2026, 5, 10, 12, 0);
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly IExpenseRepository _repo;
    private readonly IUserService _userService;
    private readonly IAuditViewerService _auditViewer = Substitute.For<IAuditViewerService>();
    private readonly IFinanceService _finance = Substitute.For<IFinanceService>();
    private readonly IUserDataContributor _sut;

    public ExpenseReportServiceGdprTests()
    {
        _repo = Substitute.For<IExpenseRepository>();
        _userService = Substitute.For<IUserService>();
        var auditLogService = Substitute.For<IAuditLogService>();

        _auditViewer.GetFilteredAsync(
                subjectType: Arg.Any<string?>(),
                subjectId: Arg.Any<Guid?>(),
                userId: Arg.Any<Guid?>(),
                actions: Arg.Any<IReadOnlyList<string>?>(),
                limit: Arg.Any<int>(),
                ct: Arg.Any<CancellationToken>())
            .Returns([]);

        _sut = new ExpenseReportService(_repo, Substitute.For<IFileStorage>(), Substitute.For<IBudgetService>(), _userService, Substitute.For<Humans.Auth.Contracts.ISystemRoleService>(),
            auditLogService, _auditViewer, Substitute.For<IHoldedService>(), _finance, Substitute.For<IFinanceWrite>(), Substitute.For<Humans.Preapprovals.Contracts.IPreapprovalService>(),
            Substitute.For<Humans.Preapprovals.Contracts.IPreapprovalWrite>(), new FakeClock(FakeNow), NullLogger<ExpenseReportService>.Instance,
            Options.Create(new TravelReimbursementConfig()));
    }

    private static UserInfo WrapInUserInfo(Guid userId, ProfileInfo profile) =>
        UserInfo.Create(
            user: new User
            {
                Id = userId,
                PreferredLanguage = "en",
                CreatedAt = FakeNow,
            },
            userEmails: [],
            externalLogins: [],
            profile: profile);

    private static ExpenseReportDto MakeReport(Guid submitterId) =>
        new()
        {
            Id = Guid.NewGuid(),
            SubmitterUserId = submitterId,
            HoldedAccountNumber = 0,
            BudgetCategoryId = Guid.NewGuid(),
            BudgetYearId = Guid.NewGuid(),
            Status = ExpenseReportStatus.Approved,
            PayeeName = "Alice",
            PayeeIban = "ES1234567890123456789012",
            Total = 100m,
            CreatedAt = Instant.FromUtc(2026, 4, 1, 10, 0),
            UpdatedAt = Instant.FromUtc(2026, 4, 1, 10, 0),
            Lines = new List<ExpenseLineDto>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    Description = "Flight ticket",
                    Amount = 100m,
                    LineType = ExpenseLineType.Receipt,
                    SortOrder = 1,
                    AttachmentId = null,
                    Attachment = null,
                }
            }
        };

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Export_OwnReport_HasDatesWithMaskedIban(bool approved)
    {
        var report = MakeReport(UserId) with
        {
            SubmittedAt = approved ? Instant.FromUtc(2026, 4, 2, 11, 0) : null,
            ApprovedAt = approved ? Instant.FromUtc(2026, 4, 3, 12, 0) : null
        };
        _repo.GetForSubmitterAsync(UserId, Arg.Any<CancellationToken>())
            .Returns([report]);

        _userService.GetUserInfoAsync(UserId, Arg.Any<CancellationToken>())
            .Returns(WrapInUserInfo(UserId, UserFixtures.Profile()));

        var slices = await _sut.ContributeForUserAsync(UserId, CancellationToken.None);

        slices.Should().HaveCount(2);

        var reportsSlice = slices.Single(s => string.Equals(s.SectionName, "ExpenseReports", StringComparison.Ordinal));
        reportsSlice.Data.Should().NotBeNull();

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(reportsSlice.Data));
        var row = json.RootElement[0];
        using var scope = new AssertionScope();
        row.GetProperty("CreatedAt").GetRawText().Should().Be("\"2026-04-01T10:00:00Z\"");
        row.GetProperty("SubmittedAt").GetRawText().Should().Be(approved ? "\"2026-04-02T11:00:00Z\"" : "null");
        row.GetProperty("ApprovedAt").GetRawText().Should().Be(approved ? "\"2026-04-03T12:00:00Z\"" : "null");
        row.GetProperty("PayeeIban").GetString().Should().Be("ES12****012");
    }

    [HumansFact]
    public async Task PayeeIban_InReports_IsMasked()
    {
        var report = MakeReport(UserId);
        _repo.GetForSubmitterAsync(UserId, Arg.Any<CancellationToken>())
            .Returns([report]);
        _userService.GetUserInfoAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((UserInfo?)null);

        var slices = await _sut.ContributeForUserAsync(UserId, CancellationToken.None);

        // PayeeIban in the report should be masked
        var reportsSlice = slices.Single(s => string.Equals(s.SectionName, "ExpenseReports", StringComparison.Ordinal));
        var json = JsonSerializer.Serialize(reportsSlice.Data);
        json.Should().Contain("ES12****012");
        json.Should().NotContain("ES1234567890123456789012");
    }

    [HumansFact]
    public async Task NoReports_ReportsSliceIsNull()
    {
        _repo.GetForSubmitterAsync(UserId, Arg.Any<CancellationToken>())
            .Returns([]);
        _userService.GetUserInfoAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((UserInfo?)null);

        var slices = await _sut.ContributeForUserAsync(UserId, CancellationToken.None);

        var reportsSlice = slices.Single(s => string.Equals(s.SectionName, "ExpenseReports", StringComparison.Ordinal));
        reportsSlice.Data.Should().BeNull("null data is dropped by the GDPR orchestrator");
    }

    [HumansFact]
    public async Task Export_MergedAuditSubject_MasksIban()
    {
        _repo.GetForSubmitterAsync(UserId, Arg.Any<CancellationToken>())
            .Returns([]);
        _userService.GetUserInfoAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((UserInfo?)null);

        var entry = Event(
            ExpensesAuditActions.ExpenseSubmit,
            Guid.NewGuid(),
            "Submitted with ES1234567890123456789012",
            actorUserId: UserId,
            targetId: Guid.NewGuid(),
            targetType: AuditSubjectTypes.User);

        _auditViewer.GetForUserAsync(
                userId: UserId,
                count: 10_000,
                actions: Arg.Is<IReadOnlyList<string>?>(a => a != null && a.Contains(ExpensesAuditActions.ExpenseSubmit.Name, StringComparer.Ordinal)),
                ct: Arg.Any<CancellationToken>())
            .Returns([entry]);

        var slices = await _sut.ContributeForUserAsync(UserId, CancellationToken.None);

        var auditSlice = slices.Single(s => string.Equals(s.SectionName, "ExpenseAuditLog", StringComparison.Ordinal));
        var json = JsonSerializer.Serialize(auditSlice.Data);
        json.Should().Contain(entry.SubjectId.ToString());
        json.Should().Contain("ES12****012");
        json.Should().NotContain("ES1234567890123456789012");
    }

    [HumansFact]
    public async Task Export_DecisionsOnOwnReports_AreIncluded()
    {
        var report = MakeReport(UserId) with
        {
            MaxAmount = 80m,
            LastRejectionReason = "Receipt unreadable",
            LastRejectedAt = FakeNow,
        };
        _repo.GetForSubmitterAsync(UserId, Arg.Any<CancellationToken>()).Returns([report]);

        var approval = Event(ExpensesAuditActions.ExpenseApprove, report.Id, "Finance approved expense report.",
            actorUserId: Guid.NewGuid());
        _auditViewer.GetFilteredAsync(
                subjectType: "ExpenseReport",
                subjectId: report.Id,
                userId: Arg.Any<Guid?>(),
                actions: Arg.Any<IReadOnlyList<string>?>(),
                limit: Arg.Any<int>(),
                ct: Arg.Any<CancellationToken>())
            .Returns([approval]);

        var slices = await _sut.ContributeForUserAsync(UserId, CancellationToken.None);

        var reportsJson = JsonSerializer.Serialize(slices.Single(s => string.Equals(s.SectionName, "ExpenseReports", StringComparison.Ordinal)).Data);
        reportsJson.Should().Contain("Receipt unreadable").And.Contain("\"MaxAmount\":80");
        var auditJson = JsonSerializer.Serialize(slices.Single(s => string.Equals(s.SectionName, "ExpenseAuditLog", StringComparison.Ordinal)).Data);
        auditJson.Should().Contain("Finance approved expense report.");
    }

    private static AuditEntry Event(
        AuditActionDefinition action,
        Guid subjectId,
        string description,
        Guid? actorUserId,
        string subjectType = ExpensesAuditSubjectTypes.Report,
        Guid? targetId = null,
        string? targetType = null) =>
        new(Guid.NewGuid(), FakeNow, action, actorUserId, null, subjectType, subjectId,
            null, null, null, null, null, targetId, targetType, description);
}
