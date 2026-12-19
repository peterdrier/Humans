using AwesomeAssertions;
using System.Globalization;
using System.Resources;
using Humans.Base.Extensions;
using Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Humans.Auth.Tests.Infrastructure;
using Humans.Auth.Contracts;
using Humans.Auth.Data;
using Humans.Auth.Domain;
using Humans.Auth.Services;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Notifications.Contracts;
using Humans.Permissions.Contracts;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Humans.Camps.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;



namespace Humans.Auth.Tests.Services;

public sealed class SystemRoleServiceTests : AuthTestHarness
{
    private readonly ISystemRoleRepository _repository;
    private readonly IUserService _userService;
    private readonly CachingSystemRoleService _rowCache;
    private readonly SystemRoleService _service;
    private readonly ICurrentUserContext _caller = Substitute.For<ICurrentUserContext>();

    public SystemRoleServiceTests()
        : base(Instant.FromUtc(2026, 2, 15, 15, 30))
    {
        _repository = new SystemRoleRepository(AuthDbFactory);
        _caller.SystemName.Returns((string?)null);

        _userService = NewStubUserService();

        // The real row cache, wrapping the service under test the way Section.cs wires it,
        // so eviction is asserted on what a cached read returns, not on a call count.
        var services = new ServiceCollection();
        services.AddKeyedScoped<ISystemRoleManagement>(
            CachingSystemRoleService.InnerServiceKey, (_, _) => _service!);
        _rowCache = new CachingSystemRoleService(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Clock,
            NullLogger<CachingSystemRoleService>.Instance);

        _service = new SystemRoleService(
            _repository,
            _userService,
            AuditLog,
            Notifier,
            _rowCache,
            TestRoles.Catalog(),
            Clock,
            NullLogger<SystemRoleService>.Instance,
            _caller,
            [DeclaredPermissions()]);
    }

    private static ISectionPermissions DeclaredPermissions()
    {
        var section = Substitute.For<ISectionPermissions>();
        section.Permissions.Returns([new Permission(
            "EarlyEntry.View", "See the roster", "", [], TopLevelOnly: false, AdminRoles: [], typeof(SystemRoleServiceTests))]);
        return section;
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public async Task AssignRole_UnavailableTarget_Refuses(UserState? state)
    {
        var userId = Guid.NewGuid();
        if (state is not null)
        {
            await SeedUserAsync(userId, "Target");
            var target = (await _userService.GetRawUserInfoAsync(userId))!
                with
            { State = state.Value, };
            _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(target);
        }

        var result = await _service.AssignRoleAsync(userId, RoleNames.Board, Guid.NewGuid(), null);

        result.Should().Be(new SystemRoleResult(false, "UserUnavailable"));
        AuthDb.SystemRoles.Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AssignRole_ArchivedTarget_DoesNotGrantSurvivor()
    {
        var archivedId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        await SeedUserAsync(archivedId, "Archived");
        await SeedUserAsync(survivorId, "Survivor");
        var archived = (await _userService.GetRawUserInfoAsync(archivedId))!;
        var survivor = (await _userService.GetRawUserInfoAsync(survivorId))!;
        _userService.GetRawUserInfoAsync(archivedId, Arg.Any<CancellationToken>()).Returns(archived with { State = UserState.Merged });
        _userService.GetUserInfoAsync(archivedId, Arg.Any<CancellationToken>()).Returns(survivor with { MergedUserIds = [archivedId] });

        var result = await _service.AssignRoleAsync(archivedId, RoleNames.Admin, Guid.NewGuid(), null);

        result.Should().Be(new SystemRoleResult(false, "UserUnavailable"));
        AuthDb.SystemRoles.Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifier.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AssignRole_EvictsRowCache()
    {
        // The row cache is a Singleton holding every auth_role_assignments row; a write
        // that skips the eviction leaves every reader on stale roles until restart.
        var userId = Guid.NewGuid();
        var assignerId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target User");
        await SeedUserAsync(assignerId, "Admin User");
        (await _rowCache.GetActiveForUserAsync(userId))
            .Should().BeEmpty();

        await _service.AssignRoleAsync(
            userId, RoleNames.Board, assignerId, null);

        (await _rowCache.GetActiveForUserAsync(userId))
            .Select(r => r.RoleName).Should().Equal(RoleNames.Board);
        await AuditLog.Received(1).LogAsync(
            AuthAuditActions.RoleAssigned, nameof(User), userId,
            Arg.Is<string>(d => d.Contains(RoleNames.Board, StringComparison.Ordinal)),
            assignerId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task RevokeRole_EvictsRowCache()
    {
        var userId = Guid.NewGuid();
        var revokerId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target User");
        await SeedUserAsync(revokerId, "Admin User");
        var assignment = await AddAssignmentAsync(
            userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(1), null);
        (await _rowCache.GetActiveForUserAsync(userId))
            .Select(r => r.RoleName).Should().Equal(RoleNames.Board);

        await _service.RevokeRoleAsync(
            assignment.Id, revokerId, null);

        (await _rowCache.GetActiveForUserAsync(userId))
            .Should().BeEmpty();
        await AuditLog.Received(1).LogAsync(
            AuthAuditActions.RoleRevoked, nameof(User), userId,
            Arg.Is<string>(d => d.Contains(RoleNames.Board, StringComparison.Ordinal)),
            revokerId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AssignRoleAsync_NotesOverColumnLimit_RefusedWithoutWriting()
    {
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");

        var refused = await _service.AssignRoleAsync(
            userId, RoleNames.Board, Guid.NewGuid(), new string('x', 2001));
        var accepted = await _service.AssignRoleAsync(
            userId, RoleNames.Admin, Guid.NewGuid(), new string('x', 2000));

        refused.ErrorKey.Should().Be("NotesTooLong");
        accepted.Success.Should().BeTrue();
        (await AuthDb.SystemRoles.AsNoTracking().Where(r => r.UserId == userId)
            .Select(r => r.RoleName).ToListAsync()).Should().Equal(RoleNames.Admin);
    }

    [HumansFact]
    public async Task RevokeRole_NotesOverLimit_IsRefused()
    {
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        var existingNotes = new string('x', 1990);
        var assignment = await AddAssignmentAsync(
            userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(1), null,
            notes: existingNotes);

        var result = await _service.RevokeRoleAsync(assignment.Id, Guid.NewGuid(), "stepping down");

        result.ErrorKey.Should().Be("NotesTooLong");
        var row = await AuthDb.SystemRoles.AsNoTracking().SingleAsync(r => r.Id == assignment.Id);
        row.ValidTo.Should().BeNull();
        row.Notes.Should().Be(existingNotes);
    }

    [HumansFact]
    public async Task RevokeRoleAsync_AlreadyEnded_ReturnsRoleNotActive()
    {
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        var assignment = await AddAssignmentAsync(
            userId,
            RoleNames.Board,
            Clock.GetCurrentInstant() - Duration.FromDays(10),
            Clock.GetCurrentInstant() - Duration.FromDays(1));

        var result = await _service.RevokeRoleAsync(
            assignment.Id, Guid.NewGuid(), null);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("RoleNotActive");
    }

    [HumansFact]
    public async Task RevokeRoleAsync_NotYetActive_ReturnsRoleNotActive()
    {
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        var assignment = await AddAssignmentAsync(
            userId, RoleNames.Board, Clock.GetCurrentInstant() + Duration.FromDays(1), null);

        var result = await _service.RevokeRoleAsync(
            assignment.Id, Guid.NewGuid(), null);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("RoleNotActive");
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    [InlineData("")]
    [InlineData("not-a-culture")]
    [InlineData("pt")]
    [InlineData("lookup-fails")]
    public async Task RoleChanges_NotifyInTheRecipientsLanguage(string language)
    {
        using var actorCulture = new CultureScope("en");
        var userId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        var user = (await _userService.GetUserInfoAsync(userId))!;
        if (string.Equals(language, "lookup-fails", StringComparison.Ordinal))
            _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromException<UserInfo?>(new IOException("Directory unavailable")));
        else
            _userService.GetUserInfoAsync(userId, Arg.Any<CancellationToken>())
                .Returns(user with { PreferredLanguage = language });

        var assigned = await _service.AssignRoleAsync(userId, RoleNames.Board, actorId, null);
        var row = await AuthDb.SystemRoles.AsNoTracking().SingleAsync(r => r.UserId == userId);
        var ended = await _service.RevokeRoleAsync(row.Id, actorId, null);

        assigned.Success.Should().BeTrue();
        ended.Success.Should().BeTrue();
        var notices = Notifier.ReceivedCalls().ToList();
        notices.Should().HaveCount(2);
        var expected = CultureInfo.GetCultureInfo(CultureCatalog.SupportedCultureCodes.Contains(language, StringComparer.Ordinal)
            ? language : CultureCatalog.DefaultCultureCode);
        var resources = new ResourceManager(typeof(AuthResource));
        notices[0].GetArguments()[3].Should().Be(
            string.Format(expected, resources.GetString("Auth_Notification_RoleAssigned", expected)!, RoleNames.Board));
        notices[1].GetArguments()[3].Should().Be(
            string.Format(expected, resources.GetString("Auth_Notification_RoleRevoked", expected)!, RoleNames.Board));
        foreach (var notice in notices)
        {
            notice.GetArguments()[4].Should().BeEquivalentTo(new[] { userId });
            notice.GetArguments()[6].Should().Be("/Profile");
            notice.GetArguments()[10].Should().Be(CancellationToken.None);
        }
    }

    [HumansFact]
    public async Task AssignRoleAsync_NotificationThrows_StillSucceeds()
    {
        // The in-app notification is best-effort. A Notifications outage must not
        // roll a system role back or surface as a failure to the admin.
        var userId = Guid.NewGuid();
        var assignerId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        await SeedUserAsync(assignerId, "Admin");
        Notifier
            .SendAsync(
                Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("notifications down"));

        var result = await _service.AssignRoleAsync(
            userId, RoleNames.Board, assignerId, null);

        result.Success.Should().BeTrue();
        var rows = await AuthDb.SystemRoles.AsNoTracking()
            .Where(ra => ra.UserId == userId)
            .ToListAsync();
        rows.Should().ContainSingle();
    }

    [HumansFact]
    public async Task RevokeRoleAsync_NotificationThrows_StillSucceeds()
    {
        var userId = Guid.NewGuid();
        var revokerId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        await SeedUserAsync(revokerId, "Admin");
        var assignment = await AddAssignmentAsync(
            userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(1), null);
        Notifier
            .SendAsync(
                Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("notifications down"));

        var result = await _service.RevokeRoleAsync(
            assignment.Id, revokerId, null);

        result.Success.Should().BeTrue();
        var row = await AuthDb.SystemRoles.AsNoTracking()
            .SingleAsync(ra => ra.Id == assignment.Id);
        row.ValidTo.Should().NotBeNull();
    }

    [HumansFact]
    public async Task AssignRole_AfterRevoke_WritesNewRow()
    {
        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        await SeedUserAsync(adminId, "Admin");
        var first = await AddAssignmentAsync(
            userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(10), null);
        (await _service.RevokeRoleAsync(first.Id, adminId, null))
            .Success.Should().BeTrue();

        var result = await _service.AssignRoleAsync(
            userId, RoleNames.Board, adminId, null);

        result.Success.Should().BeTrue();
        var rows = await AuthDb.SystemRoles.AsNoTracking()
            .Where(ra => ra.UserId == userId)
            .ToListAsync();
        rows.Should().HaveCount(2);
        rows.Single(ra => ra.Id == first.Id).ValidTo.Should().NotBeNull();
        rows.Single(ra => ra.Id != first.Id).ValidTo.Should().BeNull();
    }

    [HumansFact]
    public async Task RevokeAllActiveAsync_StaysSilent_UnlikeTheAdminWritePaths()
    {
        // Deliberate asymmetry: bulk revoke is the account-deletion/privacy path, not
        // an admin role-management action, so it invalidates caches but dispatches no
        // per-row notification and does not bump the nav-badge counters. The same
        // roles ended one at a time through RevokeRoleAsync do both.
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        await AddAssignmentAsync(userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(10), null);
        await AddAssignmentAsync(userId, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(5), null);

        (await _rowCache.GetActiveForUserAsync(userId))
            .Should().HaveCount(2);

        await _service.RevokeAllActiveAsync(userId);

        (await _rowCache.GetActiveForUserAsync(userId))
            .Should().BeEmpty();
        await Notifier.DidNotReceive().SendAsync(
            Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetByUserIdAsync_ReturnsSummarySnapshots()
    {
        var userId = Guid.NewGuid();
        var creatorId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target User");
        await SeedUserAsync(creatorId, "Creator User");
        var assignment = await AddAssignmentAsync(
            userId,
            RoleNames.Board,
            Clock.GetCurrentInstant() - Duration.FromDays(1),
            null,
            creatorId);

        var result = await _service.GetByUserIdAsync(userId);

        result.Should().ContainSingle();
        result[0].Id.Should().Be(assignment.Id);
        result[0].UserId.Should().Be(userId);
        result[0].RoleName.Should().Be(RoleNames.Board);
        result[0].CreatedByUserId.Should().Be(creatorId);
    }

    [HumansFact]
    public async Task GetFilteredAsync_ReturnsSummarySnapshotsForAllReturnedAssignments()
    {
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();
        var creator = Guid.NewGuid();
        await SeedUserAsync(user1, "Alice");
        await SeedUserAsync(user2, "Bob");
        await SeedUserAsync(creator, "Creator");
        await AddAssignmentAsync(user1, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(1), null, creator);
        await AddAssignmentAsync(user2, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(2), null, creator);

        var (items, total) = await _service.GetFilteredAsync(
            roleFilter: RoleNames.Board, activeOnly: true, page: 1, pageSize: 50, Clock.GetCurrentInstant());

        items.Should().HaveCount(2);
        total.Should().Be(2);
        items.Select(ra => ra.UserId).Should().BeEquivalentTo([user1, user2]);
    }

    [HumansFact]
    public async Task RevokeAllActiveAsync_EndsAllActive()
    {
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        await AddAssignmentAsync(userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(10), null);
        await AddAssignmentAsync(userId, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(5), null);

        var count = await _service.RevokeAllActiveAsync(userId);

        count.Should().Be(2);
        var remaining = await AuthDb.SystemRoles
            .AsNoTracking()
            .Where(ra => ra.UserId == userId)
            .ToListAsync();
        remaining.All(ra => ra.ValidTo.HasValue).Should().BeTrue();
    }

    [HumansFact]
    public async Task AssignRoleAsync_RoleAlreadyActive_ReturnsFailure()
    {
        var userId = Guid.NewGuid();
        var assignerId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        await SeedUserAsync(assignerId, "Admin");
        await AddAssignmentAsync(userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(1), null);

        var result = await _service.AssignRoleAsync(userId, RoleNames.Board, assignerId, null);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("RoleAlreadyActive");
    }

    [HumansFact]
    public async Task RevokeRoleAsync_NotFound_ReturnsFailure()
    {
        var result = await _service.RevokeRoleAsync(Guid.NewGuid(), Guid.NewGuid(), null);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("NotFound");
    }

    [HumansTheory]
    [InlineData(null, 0, null, false)]
    [InlineData(RoleNames.Admin, -10, null, true)]
    [InlineData(RoleNames.Admin, -30, -1, false)]
    [InlineData(RoleNames.Admin, 1, null, false)]
    [InlineData(RoleNames.Board, -10, null, false)]
    public async Task IsUserAdminAsync_HonorsActiveAdminWindow(
        string? seededRole, int validFromDays, int? validToDays, bool expected)
    {
        var user = SeedUser();
        if (seededRole is not null)
        {
            SeedSystemRole(
                user.Id,
                seededRole,
                Clock.GetCurrentInstant() + Duration.FromDays(validFromDays),
                validToDays.HasValue ? Clock.GetCurrentInstant() + Duration.FromDays(validToDays.Value) : null);
        }

        var result = await _service.IsUserAdminAsync(user.Id);

        result.Should().Be(expected);
    }

    [HumansTheory]
    [InlineData(null, 0, null, false)]
    [InlineData(RoleNames.Board, -10, null, true)]
    [InlineData(RoleNames.Board, -30, -1, false)]
    [InlineData(RoleNames.Admin, -10, null, false)]
    public async Task IsUserBoardMemberAsync_HonorsActiveBoardWindow(
        string? seededRole, int validFromDays, int? validToDays, bool expected)
    {
        var user = SeedUser();
        if (seededRole is not null)
        {
            SeedSystemRole(
                user.Id,
                seededRole,
                Clock.GetCurrentInstant() + Duration.FromDays(validFromDays),
                validToDays.HasValue ? Clock.GetCurrentInstant() + Duration.FromDays(validToDays.Value) : null);
        }

        var result = await _service.IsUserBoardMemberAsync(user.Id);

        result.Should().Be(expected);
    }

    [HumansFact]
    public async Task Reassign_EvictsRowCache()
    {
        // The merge fold reaches this service directly (IUserMerge), not through the
        // caching decorator, so the service itself must drop the row cache.
        var archived = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        await SeedUserAsync(archived, "Archived");
        await SeedUserAsync(survivor, "Survivor");
        await AddAssignmentAsync(archived, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(3), null);
        (await _rowCache.GetActiveForUserAsync(survivor)).Should().BeEmpty();

        await _service.ReassignAsync(archived, survivor, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);

        (await _rowCache.GetActiveForUserAsync(survivor))
            .Select(r => r.RoleName).Should().Equal(RoleNames.Board);
        (await _rowCache.GetActiveForUserAsync(archived)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Reassign_FormerNameDuplicate_IsDropped()
    {
        // A merge between deploy and the rename migration: the survivor already holds the role under its current
        // name, the archived account under the former one. Comparing raw names would leave two active rows for one
        // role, and ending one would not revoke the other.
        var archived = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        await SeedUserAsync(archived, "Archived");
        await SeedUserAsync(survivor, "Survivor");
        await AddAssignmentAsync(archived, TestRoles.FormerCampsAdmin, Clock.GetCurrentInstant() - Duration.FromDays(3), null);
        await AddAssignmentAsync(survivor, CampsRoles.CampsAdmin, Clock.GetCurrentInstant() - Duration.FromDays(1), null);

        await _service.ReassignAsync(archived, survivor, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);

        (await _repository.GetByUserIdAsync(survivor)).Select(r => r.RoleName).Should().Equal(CampsRoles.CampsAdmin);
        (await _repository.GetByUserIdAsync(archived)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task ContributeForUserAsync_ReturnsRoleAssignmentsSlice()
    {
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target");
        await AddAssignmentAsync(userId, RoleNames.Board, Clock.GetCurrentInstant() - Duration.FromDays(1), null);

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);

        slices.Should().ContainSingle();
        slices[0].SectionName.Should().Be(
            SystemRoleService.SystemRoles);
    }

    [HumansFact]
    public async Task AssignRoleAsync_RefusesARoleTheCatalogDoesNotList()
    {
        var userId = Guid.NewGuid();
        var assignerId = Guid.NewGuid();
        await SeedUserAsync(userId, "Target User");
        await SeedUserAsync(assignerId, "Admin User");

        var result = await _service.AssignRoleAsync(
            userId, "RoleNobodyDeclared", assignerId, null);

        result.Should().Be(new SystemRoleResult(false, "UnknownRole"));
        (await _repository.GetByUserIdAsync(userId)).Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task FormerNameRow_ReadsAsCurrentRole()
    {
        // Between deploy and the backfill, rows still carry the old name; nobody may lose the role meanwhile.
        var userId = Guid.NewGuid();
        await SeedUserAsync(userId, "Camps Admin");
        SeedSystemRole(userId, TestRoles.FormerCampsAdmin, Clock.GetCurrentInstant() - Duration.FromDays(1));

        (await _service.HasActiveRoleAsync(userId, CampsRoles.CampsAdmin))
            .Should().BeTrue();
        (await _service.GetActiveForUserAsync(userId))
            .Select(r => r.RoleName).Should().Equal(CampsRoles.CampsAdmin);
        (await _service.GetActiveUserIdsInRoleAsync(CampsRoles.CampsAdmin))
            .Should().Equal(userId);
        (await _service.GetActiveCountsByRoleAsync())
            .Should().ContainKey(CampsRoles.CampsAdmin).WhoseValue.Should().Be(1);
    }

    [HumansFact]
    public async Task AssignRoleAsync_SeesAnActiveRowUnderTheFormerName()
    {
        var userId = Guid.NewGuid();
        var assignerId = Guid.NewGuid();
        await SeedUserAsync(userId, "Camps Admin");
        await SeedUserAsync(assignerId, "Admin User");
        SeedSystemRole(userId, TestRoles.FormerCampsAdmin, Clock.GetCurrentInstant() - Duration.FromDays(1));

        var result = await _service.AssignRoleAsync(
            userId, CampsRoles.CampsAdmin, assignerId, null);

        result.Should().Be(new SystemRoleResult(false, "RoleAlreadyActive"));
    }

    [HumansFact]
    public async Task RewriteFormerNames_RewritesEveryRow()
    {
        var campsUser = Guid.NewGuid();
        var usersUser = Guid.NewGuid();
        var boardUser = Guid.NewGuid();
        await SeedUserAsync(campsUser, "Camps Admin");
        await SeedUserAsync(usersUser, "Users Admin");
        await SeedUserAsync(boardUser, "Board Member");
        var past = Clock.GetCurrentInstant() - Duration.FromDays(30);
        SeedSystemRole(campsUser, TestRoles.FormerCampsAdmin, past);
        // An ended row is rewritten too: history reads under the current name.
        SeedSystemRole(usersUser, TestRoles.FormerUsersAdmin, past, past + Duration.FromDays(1));
        SeedSystemRole(boardUser, RoleNames.Board, past);

        var pending = await _service.GetRowsUnderFormerNamesAsync(CancellationToken.None);
        pending.Select(r => (r.UserId, r.StoredName, r.CurrentName)).Should().BeEquivalentTo(
        [
            (campsUser, TestRoles.FormerCampsAdmin, CampsRoles.CampsAdmin),
            (usersUser, TestRoles.FormerUsersAdmin, UsersRoles.UsersAdmin),
        ]);

        (await _service.RewriteFormerNamesAsync(CancellationToken.None)).Should().Be(2);

        AuthDb.SystemRoles.AsNoTracking().Select(r => r.RoleName).ToList()
            .Should().BeEquivalentTo([CampsRoles.CampsAdmin, UsersRoles.UsersAdmin, RoleNames.Board]);
        (await _service.GetRowsUnderFormerNamesAsync(CancellationToken.None)).Should().BeEmpty();
        (await _service.RewriteFormerNamesAsync(CancellationToken.None)).Should().Be(0);
    }

    [HumansFact]
    public async Task EndRetiredRoles_ActiveRetiredRow_IsRevoked()
    {
        var retiredUser = Guid.NewGuid();
        var boardUser = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var past = Clock.GetCurrentInstant() - Duration.FromDays(30);
        var retired = await AddAssignmentAsync(retiredUser, "ShiftsNoInfo", past, null);
        await AddAssignmentAsync(retiredUser, "ShiftsNoInfo", past, past + Duration.FromDays(1));
        await AddAssignmentAsync(boardUser, RoleNames.Board, past, null);

        (await _service.EndRetiredRolesAsync(actorId, CancellationToken.None)).Should().Be(1);

        (await AuthDb.SystemRoles.AsNoTracking().SingleAsync(r => r.Id == retired.Id)).ValidTo.Should().Be(Clock.GetCurrentInstant());
        (await _service.GetActiveRowsUnderRetiredNamesAsync(CancellationToken.None)).Should().BeEmpty();
        (await _repository.HasActiveRoleAsync(boardUser, [RoleNames.Board], Clock.GetCurrentInstant())).Should().BeTrue();
        await AuditLog.Received(1).LogAsync(
            AuthAuditActions.RoleRevoked, nameof(User), retiredUser,
            Arg.Is<string>(d => d.Contains("ShiftsNoInfo", StringComparison.Ordinal)),
            actorId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SetRolePermissions_Admin_GrantsHoldersTheKey()
    {
        var adminId = await SignInAdminAsync();
        var holderId = Guid.NewGuid();
        await AddAssignmentAsync(holderId, TeamsRoles.TeamsAdmin, Clock.GetCurrentInstant() - Duration.FromDays(1), null);

        var result = await _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, ["EarlyEntry.View"]);

        result.Should().BeTrue();
        AuthDb.SystemRolePermissions.AsNoTracking().Select(p => p.PermissionKey).Should().Equal("EarlyEntry.View");
        await AuditLog.Received(1).LogAsync(
            AuthAuditActions.RolePermissionAdded, "SystemRole", Guid.Empty,
            "'EarlyEntry.View' added to system role 'TeamsAdmin'", adminId);
        var holding = (await _rowCache.GetHoldingsAsync()).Should().ContainSingle().Subject;
        holding.UserId.Should().Be(holderId);
        holding.Owner.Should().BeNull();
        holding.Keys.Should().Equal("EarlyEntry.View");
    }

    [HumansFact]
    public async Task SetRolePermissions_Unticked_HoldsNothing()
    {
        var adminId = await SignInAdminAsync();
        await AddAssignmentAsync(Guid.NewGuid(), TeamsRoles.TeamsAdmin, Clock.GetCurrentInstant() - Duration.FromDays(1), null);
        await _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, ["EarlyEntry.View"]);

        await _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, []);

        AuthDb.SystemRolePermissions.AsNoTracking().Should().BeEmpty();
        await AuditLog.Received(1).LogAsync(
            AuthAuditActions.RolePermissionRemoved, "SystemRole", Guid.Empty,
            "'EarlyEntry.View' removed from system role 'TeamsAdmin'", adminId);
        (await _rowCache.GetHoldingsAsync()).Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Board)]
    [InlineData("NoSuchRole")]
    public async Task SetRolePermissions_RoleCarryingNoKeys_Refused(string roleName)
    {
        await SignInAdminAsync();

        var result = await _rowCache.SetRolePermissionsAsync(roleName, ["EarlyEntry.View"]);

        result.Should().BeFalse();
        AuthDb.SystemRolePermissions.AsNoTracking().Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SetRolePermissions_UndeclaredKeyAdded_Refused()
    {
        await SignInAdminAsync();

        var result = await _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, ["EarlyEntry.View", "EarlyEntry.Roster"]);

        result.Should().BeFalse();
        AuthDb.SystemRolePermissions.AsNoTracking().Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SetRolePermissions_UndeclaredKeyHeld_KeptOrRemoved()
    {
        await SignInAdminAsync();
        AuthDb.SystemRolePermissions.Add(new SystemRolePermission
        {
            Id = Guid.NewGuid(),
            RoleName = TeamsRoles.TeamsAdmin,
            PermissionKey = "EarlyEntry.Roster",
        });
        await AuthDb.SaveChangesAsync();

        (await _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, ["EarlyEntry.Roster", "EarlyEntry.View"]))
            .Should().BeTrue();
        AuthDb.SystemRolePermissions.AsNoTracking().Select(p => p.PermissionKey)
            .Should().BeEquivalentTo("EarlyEntry.Roster", "EarlyEntry.View");

        (await _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, ["EarlyEntry.View"])).Should().BeTrue();
        AuthDb.SystemRolePermissions.AsNoTracking().Select(p => p.PermissionKey).Should().Equal("EarlyEntry.View");
    }

    [HumansFact]
    public async Task SetRolePermissions_NonAdmin_Refused()
    {
        var teamsAdminId = Guid.NewGuid();
        await AddAssignmentAsync(teamsAdminId, TeamsRoles.TeamsAdmin, Clock.GetCurrentInstant() - Duration.FromDays(1), null);
        _caller.RequireUserId().Returns(teamsAdminId);

        var act = () => _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, ["EarlyEntry.View"]);

        await act.Should().ThrowAsync<AccessDeniedException>().WithMessage("Only an Admin*");
        AuthDb.SystemRolePermissions.AsNoTracking().Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SetRolePermissions_SystemCaller_AuditsTheJob()
    {
        _caller.SystemName.Returns("demo-world");

        await _rowCache.SetRolePermissionsAsync(TeamsRoles.TeamsAdmin, ["EarlyEntry.View"]);

        await AuditLog.Received(1).LogAsync(
            AuthAuditActions.RolePermissionAdded, "SystemRole", Guid.Empty,
            "'EarlyEntry.View' added to system role 'TeamsAdmin'", "demo-world");
    }

    private async Task<Guid> SignInAdminAsync()
    {
        var adminId = Guid.NewGuid();
        await AddAssignmentAsync(adminId, RoleNames.Admin, Clock.GetCurrentInstant() - Duration.FromDays(1), null);
        _caller.RequireUserId().Returns(adminId);
        return adminId;
    }

    private Task SeedUserAsync(Guid userId, string displayName)
    {
        SeedUser(userId, displayName);
        return Task.CompletedTask;
    }

    private async Task<SystemRole> AddAssignmentAsync(
        Guid userId, string roleName, Instant validFrom, Instant? validTo, Guid? createdByUserId = null,
        string? notes = null)
    {
        var assignment = new SystemRole
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            RoleName = roleName,
            ValidFrom = validFrom,
            ValidTo = validTo,
            CreatedAt = validFrom,
            CreatedByUserId = createdByUserId ?? Guid.NewGuid(),
            Notes = notes,
        };

        AuthDb.SystemRoles.Add(assignment);

        await AuthDb.SaveChangesAsync();
        return assignment;
    }
}
