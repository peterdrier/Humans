using Humans.AuditLog.Data;
using Humans.Base.Extensions;
using Humans.Audit.Data;
using Humans.Audit.Domain;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Humans.Audit.Contracts;
using Humans.Audit.Services;
using Humans.Users.Contracts;
using Xunit;

namespace Humans.Audit.Tests;

public class AuditLogServiceTests : IDisposable
{
    private readonly AuditLogDbContext _dbContext;
    private readonly FakeClock _clock;
    private readonly IUserService _userService;
    private readonly FakeCurrentUserContext _caller = new();
    private readonly AuditLogService _service;
    private static readonly AuditActionRegistry Registry = new([new TestActions()]);

    public AuditLogServiceTests()
    {
        var options = TestDbOptions.InMemory<AuditLogDbContext>();

        _dbContext = new AuditLogDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0));
        var repo = new AuditLogRepository(new TestDbContextFactory<AuditLogDbContext>(options));
        _userService = Substitute.For<IUserService>();
        // Default: nothing merged into anybody.
        _service = new AuditLogService(repo, _userService, Registry, _caller, _clock, NullLogger<AuditLogService>.Instance);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        GC.SuppressFinalize(this);
    }

    [HumansFact]
    public async Task LogAsync_SignedInCaller_RecordsActor()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        _caller.AsUser(actorId);

        await _service.LogAsync(TestActions.MemberSuspended, nameof(User), Guid.NewGuid(), "Suspended", targetId, "Team");

        var entry = await _dbContext.AuditLogEntries.AsNoTracking().SingleAsync();
        entry.ActorUserId.Should().Be(actorId);
        entry.JobName.Should().BeNull();
        entry.TargetId.Should().Be(targetId);
        entry.TargetType.Should().Be("Team");
    }

    [HumansFact]
    public async Task LogAsync_SystemCaller_RecordsJobName()
    {
        _caller.AsSystem("SystemTeamSyncJob");

        await _service.LogAsync(TestActions.VolunteerApproved, nameof(User), Guid.NewGuid(), "Auto-approved");

        var entry = await _dbContext.AuditLogEntries.AsNoTracking().SingleAsync();
        entry.ActorUserId.Should().BeNull();
        entry.JobName.Should().Be("SystemTeamSyncJob");
    }

    [HumansFact]
    public async Task LogAsync_NoCaller_Throws()
    {
        var act = () => _service.LogAsync(TestActions.VolunteerApproved, nameof(User), Guid.NewGuid(), "Auto-approved");

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*no caller*");
        (await _dbContext.AuditLogEntries.AnyAsync()).Should().BeFalse();
    }

    [HumansFact]
    public async Task LogAsync_JobOverload_PersistsEntry()
    {
        var subjectId = Guid.NewGuid();

        await _service.LogAsync(
            TestActions.VolunteerApproved, nameof(User), subjectId,
            "Auto-approved", "SystemTeamSyncJob");

        var entry = await _dbContext.AuditLogEntries.AsNoTracking().SingleAsync();
        entry.Action.Should().Be(TestActions.VolunteerApproved.Name);
        entry.SubjectType.Should().Be("User");
        entry.SubjectId.Should().Be(subjectId);
        entry.Description.Should().Be("Auto-approved");
        entry.ActorUserId.Should().BeNull();
        entry.JobName.Should().Be("SystemTeamSyncJob");
        entry.OccurredAt.Should().Be(_clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task LogAsync_HumanOverload_PersistsEntryWithActorFields()
    {
        var subjectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();

        await _service.LogAsync(
            TestActions.MemberSuspended, nameof(User), subjectId,
            "Suspended for inactivity", actorId);

        var entry = await _dbContext.AuditLogEntries.AsNoTracking().SingleAsync();
        entry.ActorUserId.Should().Be(actorId);
        entry.Action.Should().Be(TestActions.MemberSuspended.Name);
        entry.SubjectType.Should().Be("User");
        entry.SubjectId.Should().Be(subjectId);
        entry.Description.Should().Be("Suspended for inactivity");
        entry.OccurredAt.Should().Be(_clock.GetCurrentInstant());
    }

    [HumansFact]
    public async Task LogAsync_PersistsImmediatelyWithoutCallerSaveChanges()
    {
        var subjectId = Guid.NewGuid();

        await _service.LogAsync(
            TestActions.RoleAssigned, nameof(User), subjectId,
            "Assigned Board role", "TestJob");

        // Each entry is persisted immediately through the repository; the caller never calls SaveChanges.
        (await _dbContext.AuditLogEntries.AsNoTracking().CountAsync()).Should().Be(1);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LogAsync_PreservesFullDescriptionWithinItsStorageColumn(bool systemAction)
    {
        // A valid 4000-character Workgroup disposition note gains an action/title prefix.
        var description = $"Recorded Accepted on 'Proposal': {new string('x', 4000)}";
        if (systemAction)
            await _service.LogAsync(TestActions.WorkgroupDispositionRecorded, "WorkgroupDocument",
                Guid.NewGuid(), description, "TestJob");
        else
            await _service.LogAsync(TestActions.WorkgroupDispositionRecorded, "WorkgroupDocument",
                Guid.NewGuid(), description, Guid.NewGuid());

        var entry = await _dbContext.AuditLogEntries.AsNoTracking()
            .SingleAsync();
        entry.Description.Should().Be(description);
        // InMemory does not enforce varchar bounds; verify the complete entry fits the real mapping.
        var mapping = _dbContext.Model.FindEntityType(typeof(AuditLogEntry))!;
        entry.Description.Length.Should().BeLessThanOrEqualTo(
            mapping.FindProperty(nameof(AuditLogEntry.Description))!.GetMaxLength() ?? int.MaxValue);
    }

    [HumansFact]
    public async Task GetFilteredAsync_NoFilter_ReturnsAllWithCorrectTotalCount()
    {
        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", Guid.NewGuid(), now - Duration.FromHours(2));
        SeedAuditLogEntry(TestActions.MemberSuspended, "User", Guid.NewGuid(), now - Duration.FromHours(1));
        SeedAuditLogEntry(TestActions.RoleAssigned, "User", Guid.NewGuid(), now);
        await _dbContext.SaveChangesAsync();

        var (items, totalCount, _) = await _service.GetFilteredAsync(null, 1, 10);

        items.Should().HaveCount(3);
        totalCount.Should().Be(3);
    }

    [HumansFact]
    public async Task GetFilteredAsync_FiltersByAction()
    {
        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", Guid.NewGuid(), now - Duration.FromHours(2));
        SeedAuditLogEntry(TestActions.MemberSuspended, "User", Guid.NewGuid(), now - Duration.FromHours(1));
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", Guid.NewGuid(), now);
        await _dbContext.SaveChangesAsync();

        var (items, totalCount, _) = await _service.GetFilteredAsync("VolunteerApproved", 1, 10);

        items.Should().HaveCount(2);
        totalCount.Should().Be(2);
        items.Should().OnlyContain(e => e.Action == TestActions.VolunteerApproved.Name);
    }

    [HumansFact]
    public async Task GetFilteredAsync_ReturnsAlertCountsForTheDeclaredAlertActions()
    {
        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.AnomalousPermissionDetected, "GoogleResource", Guid.NewGuid(), now);
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", Guid.NewGuid(), now - Duration.FromHours(1));
        await _dbContext.SaveChangesAsync();

        var (items, totalCount, alertCounts) = await _service.GetFilteredAsync("VolunteerApproved", 1, 10);

        items.Should().HaveCount(1);
        totalCount.Should().Be(1);
        alertCounts.Should().Equal(new Dictionary<string, int>(StringComparer.Ordinal) { [TestActions.AnomalousPermissionDetected.Name] = 1 });
    }

    [HumansFact]
    public async Task GetFilteredAsync_ActionFilter_IgnoresCase()
    {
        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", Guid.NewGuid(), now);
        SeedAuditLogEntry(TestActions.MemberSuspended, "User", Guid.NewGuid(), now);
        await _dbContext.SaveChangesAsync();

        var (items, _, _) = await _service.GetFilteredAsync("volunteerapproved", 1, 10);

        items.Should().ContainSingle().Which.Action.Should().Be(TestActions.VolunteerApproved.Name);
    }

    [HumansFact]
    public async Task GetFilteredAsync_Pagination()
    {
        var now = _clock.GetCurrentInstant();
        for (var i = 0; i < 5; i++)
        {
            SeedAuditLogEntry(TestActions.VolunteerApproved, "User", Guid.NewGuid(),
                now - Duration.FromHours(i));
        }
        await _dbContext.SaveChangesAsync();

        var (items, totalCount, _) = await _service.GetFilteredAsync(null, 2, 2);

        items.Should().HaveCount(2);
        totalCount.Should().Be(5);
    }

    [HumansFact]
    public async Task GetByUserAsync_MatchesEntityIdOrRelatedEntityId()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", userId,
            now - Duration.FromHours(1));
        SeedAuditLogEntry(TestActions.RoleAssigned, "Team", Guid.NewGuid(),
            now, targetId: userId);
        SeedAuditLogEntry(TestActions.MemberSuspended, "User", Guid.NewGuid(),
            now - Duration.FromHours(2));
        await _dbContext.SaveChangesAsync();

        var result = await _service.GetByUserAsync(userId, 10);

        result.Should().HaveCount(2);
    }

    [HumansFact]
    public async Task GetByUserAsync_RespectsCountLimit()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        for (var i = 0; i < 5; i++)
        {
            SeedAuditLogEntry(TestActions.VolunteerApproved, "User", userId,
                now - Duration.FromHours(i));
        }
        await _dbContext.SaveChangesAsync();

        var result = await _service.GetByUserAsync(userId, 3);

        result.Should().HaveCount(3);
    }

    [HumansFact]
    public async Task GetByUserAsync_OrdersByOccurredAtDesc()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        var older = SeedAuditLogEntry(TestActions.VolunteerApproved, "User", userId,
            now - Duration.FromHours(2));
        var middle = SeedAuditLogEntry(TestActions.MemberSuspended, "User", userId,
            now - Duration.FromHours(1));
        var newest = SeedAuditLogEntry(TestActions.RoleAssigned, "User", userId, now);
        await _dbContext.SaveChangesAsync();

        var result = await _service.GetByUserAsync(userId, 10);

        result.Should().HaveCount(3);
        result[0].Id.Should().Be(newest.Id);
        result[1].Id.Should().Be(middle.Id);
        result[2].Id.Should().Be(older.Id);
    }

    [HumansFact]
    public async Task LogAsync_SwallowsRepoFailure_DoesNotThrow()
    {
        var throwingRepo = Substitute.For<IAuditLogRepository>();
        throwingRepo.AddAsync(Arg.Any<AuditLogEntrySnapshot>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("DB unavailable"));

        using var loggerFactory = new LoggerFactory();
        var logger = loggerFactory.CreateLogger<AuditLogService>();

        var svc = new AuditLogService(
            throwingRepo, _userService, Registry, _caller, _clock, logger);

        var act = () => svc.LogAsync(
            TestActions.VolunteerApproved, nameof(User), Guid.NewGuid(),
            "Auto-approved", "TestJob");

        await act.Should().NotThrowAsync(
            because: "audit failures are best-effort and must never propagate to the caller");
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LogAsync_RepoFailure_PreservesAuditDetailsWithoutLoggingSuccess(bool backgroundJob)
    {
        var throwingRepo = Substitute.For<IAuditLogRepository>();
        AuditLogEntrySnapshot? attempted = null;
        var failure = new InvalidOperationException("DB unavailable");
        throwingRepo.AddAsync(Arg.Do<AuditLogEntrySnapshot>(entry => attempted = entry), Arg.Any<CancellationToken>())
            .ThrowsAsync(failure);

        var capturing = new CapturingLogger<AuditLogService>();
        var svc = new AuditLogService(
            throwingRepo, _userService, Registry, _caller, _clock, capturing);
        var actorId = Guid.NewGuid();
        var personId = Guid.NewGuid();
        var relatedId = Guid.NewGuid();
        if (backgroundJob)
            await svc.LogAsync(TestActions.MemberSuspended, nameof(User), personId,
                "Suspended after review", "TestJob", relatedId, "Team");
        else
            await svc.LogAsync(TestActions.MemberSuspended, nameof(User), personId,
                "Suspended after review", actorId, relatedId, "Team");

        attempted.Should().NotBeNull();
        var error = capturing.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which;
        error.Exception.Should().BeSameAs(failure);
        error.Message.Should().Contain(attempted!.Id.ToString());
        error.Message.Should().Contain(attempted.Action);
        error.Message.Should().Contain(attempted.SubjectType);
        error.Message.Should().Contain(personId.ToString());
        error.Message.Should().Contain(attempted.Description);
        error.Message.Should().Contain(attempted.OccurredAt.ToIso8601());
        error.Message.Should().Contain(relatedId.ToString());
        error.Message.Should().Contain("Team");
        if (!backgroundJob) error.Message.Should().Contain(actorId.ToString());
        capturing.Entries.Should().NotContain(e => e.Level == LogLevel.Information);
    }

    [HumansFact]
    public async Task GetByUserAsync_SurfacesMergedSourceRows_ForFoldTarget()
    {
        var targetId = Guid.NewGuid();
        var source1 = Guid.NewGuid();
        var source2 = Guid.NewGuid();
        var unrelated = Guid.NewGuid();

        _userService.GetUserInfoAsync(targetId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(WithMergedIds(targetId, source1, source2)));

        var now = _clock.GetCurrentInstant();

        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", source1, now - Duration.FromHours(3));
        SeedAuditLogEntry(TestActions.MemberSuspended, "User", source2, now - Duration.FromHours(2));
        SeedAuditLogEntry(TestActions.RoleAssigned, "User", targetId, now - Duration.FromHours(1));
        SeedAuditLogEntry(TestActions.RoleEnded, "User", unrelated, now);
        await _dbContext.SaveChangesAsync();

        var result = await _service.GetByUserAsync(targetId, 10);

        result.Should().HaveCount(3,
            because: "GetByUserAsync chain-follows merge tombstones so source rows are visible on the fold target");
        result.Should().NotContain(e => e.SubjectId == unrelated,
            because: "rows belonging to unrelated users must not bleed into the merged view");
    }

    [HumansFact]
    public async Task GetByUserAsync_MergedAwayId_IncludesSurvivorsRows()
    {
        // The read through the archived id answers with the survivor's record, and the
        // ids unioned are that record's own (survivor first), so rows written against the
        // survivor after the merge show up beside the archived id's own history.
        var archived = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var resolved = WithMergedIds(survivor, archived);
        _userService.GetUserInfoAsync(archived, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(resolved));

        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", archived, now - Duration.FromHours(2));
        SeedAuditLogEntry(TestActions.RoleAssigned, "User", survivor, now - Duration.FromHours(1));
        await _dbContext.SaveChangesAsync();

        var result = await _service.GetByUserAsync(archived, 10);

        result.Select(e => e.SubjectId).Should().BeEquivalentTo([archived, survivor]);
    }

    [HumansFact]
    public async Task GetFilteredEntriesAsync_UserFilter_FollowsMergedIds()
    {
        var userId = Guid.NewGuid();
        var source = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(WithMergedIds(userId, source)));

        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.RoleAssigned, "Team", Guid.NewGuid(), now, actorUserId: source);
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", userId, now - Duration.FromHours(1));
        SeedAuditLogEntry(TestActions.RoleEnded, "User", Guid.NewGuid(), now - Duration.FromHours(2));
        await _dbContext.SaveChangesAsync();

        var result = await _service.GetFilteredEntriesAsync(
            subjectType: null, subjectId: null, userId: userId, actions: [], limit: 20);

        result.Select(e => e.Action).Should().Equal(TestActions.RoleAssigned.Name, TestActions.VolunteerApproved.Name);
    }

    [HumansFact]
    public async Task GetForUserAsync_ActionFilter_ExcludesActorOnlyRows()
    {
        var userId = Guid.NewGuid();
        var source = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(WithMergedIds(userId, source)));
        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.RoleAssigned, "User", userId, now - Duration.FromHours(4));
        var subject = SeedAuditLogEntry(TestActions.RoleAssigned, "User", source, now - Duration.FromHours(3));
        var profile = SeedAuditLogEntry(TestActions.RoleAssigned, "Profile", source, now - Duration.FromHours(2));
        var target = SeedAuditLogEntry(TestActions.RoleAssigned, "ExpenseReport", Guid.NewGuid(),
            now - Duration.FromHours(1), targetId: source);
        SeedAuditLogEntry(TestActions.RoleAssigned, "User", Guid.NewGuid(), now, actorUserId: userId);
        SeedAuditLogEntry(TestActions.RoleAssigned, "Profile", Guid.NewGuid(), now, actorUserId: source);
        SeedAuditLogEntry(TestActions.RoleAssigned, "ExpenseReport", Guid.NewGuid(), now, actorUserId: userId);
        SeedAuditLogEntry(TestActions.RoleEnded, "User", userId, now);
        await _dbContext.SaveChangesAsync();
        var viewer = new AuditViewerService(_service, Registry, []);

        var entries = await viewer.GetForUserAsync(userId, 3, [TestActions.RoleAssigned.Name]);

        entries.Select(e => e.Id).Should().Equal(target.Id, profile.Id, subject.Id);
    }

    [HumansFact]
    public async Task GetFilteredEntriesAsync_IncludeRelated_AddsRelatedRows()
    {
        var orderId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.RoleAssigned, "Order", orderId, now);
        SeedAuditLogEntry(TestActions.RoleEnded, "Line", Guid.NewGuid(), now - Duration.FromHours(1), targetId: orderId);
        SeedAuditLogEntry(TestActions.MemberSuspended, "Line", Guid.NewGuid(), now - Duration.FromHours(2));
        await _dbContext.SaveChangesAsync();

        var own = await _service.GetFilteredEntriesAsync(null, orderId, null, null, 20);
        var about = await _service.GetFilteredEntriesAsync(null, orderId, null, null, 20, includeTargets: true);

        own.Select(e => e.Action).Should().Equal(TestActions.RoleAssigned.Name);
        about.Select(e => e.Action).Should().Equal(TestActions.RoleAssigned.Name, TestActions.RoleEnded.Name);
    }

    [HumansFact]
    public async Task ContributeForUserAsync_MergedIds_ExportsEveryRoleRow()
    {
        var userId = Guid.NewGuid();
        var source = Guid.NewGuid();
        _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<UserInfo?>(WithMergedIds(userId, source)));

        var now = _clock.GetCurrentInstant();
        SeedAuditLogEntry(TestActions.RoleAssigned, "Team", Guid.NewGuid(), now, actorUserId: userId);
        SeedAuditLogEntry(TestActions.VolunteerApproved, "User", source, now - Duration.FromHours(1));
        SeedAuditLogEntry(TestActions.TeamMemberAdded, "Team", Guid.NewGuid(), now - Duration.FromHours(2),
            targetId: userId);
        SeedAuditLogEntry(TestActions.MemberSuspended, "User", Guid.NewGuid(), now - Duration.FromHours(3),
            actorUserId: source);
        SeedAuditLogEntry(TestActions.RoleEnded, "User", Guid.NewGuid(), now - Duration.FromHours(4));
        _dbContext.TemporaryAuditLogEntries.Add(new TemporaryAuditLogEntry
        {
            Id = Guid.NewGuid(),
            Action = TestActions.BudgetLineChanged.Name,
            SubjectType = "BudgetLine",
            SubjectId = Guid.NewGuid(),
            Description = "line moved",
            OccurredAt = now,
            ActorUserId = userId,
        });
        _dbContext.TemporaryAuditLogEntries.Add(new TemporaryAuditLogEntry
        {
            Id = Guid.NewGuid(),
            Action = TestActions.BudgetLineChanged.Name,
            SubjectType = "User",
            SubjectId = userId,
            Description = "about you",
            OccurredAt = now - Duration.FromHours(1),
        });
        await _dbContext.SaveChangesAsync();

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);
        var slice = slices.Single(s => string.Equals(s.SectionName, AuditLogService.Audit, StringComparison.Ordinal));
        using (var temporary = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
            slices.Single(s => string.Equals(s.SectionName, AuditLogService.AuditTemporary, StringComparison.Ordinal)).Data)))
            temporary.RootElement.EnumerateArray().Select(r => r.GetProperty("Description").GetString())
                .Should().Equal(null, "about you");

        using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(slice.Data));
        var rows = json.RootElement.EnumerateArray()
            .Select(r => (Action: r.GetProperty("Action").GetString(), Role: r.GetProperty("Role").GetString()))
            .ToList();
        rows.Should().BeEquivalentTo(
        [
            (Action: TestActions.RoleAssigned.Name, Role: "Actor"),
            (Action: TestActions.VolunteerApproved.Name, Role: "Subject"),
            (Action: TestActions.TeamMemberAdded.Name, Role: "Target"),
            (Action: TestActions.MemberSuspended.Name, Role: "Actor"),
        ]);
    }

    private AuditLogEntry SeedAuditLogEntry(
        AuditActionDefinition action, string subjectType, Guid subjectId, Instant occurredAt,
        Guid? targetId = null, Guid? actorUserId = null)
    {
        var entry = new AuditLogEntry
        {
            Id = Guid.NewGuid(),
            Action = action.Name,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Description = $"Test {action.Name}",
            OccurredAt = occurredAt,
            ActorUserId = actorUserId,
            TargetId = targetId,
        };
        _dbContext.AuditLogEntries.Add(entry);
        return entry;
    }

    [HumansFact]
    public async Task ImportAsync_RowAlreadyImported_IsSkipped()
    {
        var first = ImportRow(TestActions.BudgetLineChanged);
        var second = ImportRow(TestActions.BudgetLineChanged);
        await _service.ImportAsync([first]);

        var written = await _service.ImportAsync([first, second]);

        written.Should().Be(1);
        var stored = await _dbContext.TemporaryAuditLogEntries.AsNoTracking().ToListAsync();
        stored.Select(e => e.Id).Should().BeEquivalentTo([first.Id, second.Id]);
        stored.Single(e => e.Id == first.Id).OccurredAt.Should().Be(first.OccurredAt);
        (await _dbContext.AuditLogEntries.CountAsync()).Should().Be(0);
    }

    [HumansFact]
    public async Task ImportAsync_ForeverAction_Throws()
    {
        var act = () => _service.ImportAsync([ImportRow(TestActions.VolunteerApproved)]);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*kept forever*");
        (await _dbContext.TemporaryAuditLogEntries.CountAsync()).Should().Be(0);
    }

    private static TemporaryAuditImportRow ImportRow(AuditActionDefinition action) =>
        new(Guid.NewGuid(), action, "BudgetLineItem", Guid.NewGuid(), "Changed", Instant.FromUtc(2026, 1, 5, 9, 0),
            Guid.NewGuid(), null, Guid.NewGuid(), "BudgetYear");

    /// <summary>A record listing the given ids as accounts merged into <paramref name="userId"/>.</summary>
    private static UserInfo WithMergedIds(Guid userId, params Guid[] mergedUserIds)
    {
        var info = UserInfo.Create(new User { Id = userId, PreferredLanguage = "en" }, [], [], null);
        return info with { MergedUserIds = mergedUserIds };
    }
}
