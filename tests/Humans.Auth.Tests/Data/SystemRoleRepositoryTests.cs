using Humans.Teams.Contracts;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Auth.Domain;
using Humans.Auth.Data;

using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;

namespace Humans.Auth.Tests.Data;

public sealed class SystemRoleRepositoryTests : IDisposable
{
    private readonly AuthDbContext _dbContext;
    private readonly FakeClock _clock;
    private readonly SystemRoleRepository _repo;

    public SystemRoleRepositoryTests()
    {
        var options = TestDbOptions.InMemory<AuthDbContext>();
        _dbContext = new AuthDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 4, 22, 12, 0));
        _repo = new SystemRoleRepository(new TestDbContextFactory<AuthDbContext>(options));
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    [HumansFact]
    public async Task GetFilteredAsync_LargePageDoesNotWrapToEarlierAssignments()
    {
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(Guid.NewGuid(), RoleNames.Board, now - Duration.FromDays(1), null);
        var first = await _repo.GetFilteredAsync(null, true, 1, 50, now);
        first.Items.Should().ContainSingle();
        var result = await _repo.GetFilteredAsync(null, true, int.MaxValue, 50, now);
        result.Items.Should().BeEmpty();
        result.TotalCount.Should().Be(1);
    }

    [HumansFact]
    public async Task AddAsync_PersistsAssignment()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        var assignment = new SystemRole
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            RoleName = RoleNames.Board,
            ValidFrom = now,
            CreatedAt = now,
            CreatedByUserId = Guid.NewGuid(),
        };

        await _repo.AddAsync(assignment);

        var stored = await _dbContext.SystemRoles.AsNoTracking().FirstAsync(ra => ra.Id == assignment.Id);
        stored.UserId.Should().Be(userId);
        stored.RoleName.Should().Be(RoleNames.Board);
    }

    [HumansFact]
    public async Task FindForMutationAsync_ReturnsTrackedEntityThatCanBeSaved()
    {
        var assignment = await SeedAssignmentAsync(
            Guid.NewGuid(), RoleNames.Board,
            _clock.GetCurrentInstant() - Duration.FromDays(1), null);

        var tracked = await _repo.FindForMutationAsync(assignment.Id);
        tracked.Should().NotBeNull();
        tracked.ValidTo = _clock.GetCurrentInstant();
        await _repo.UpdateAsync(tracked);

        var reloaded = await _dbContext.SystemRoles.AsNoTracking().FirstAsync(ra => ra.Id == assignment.Id);
        reloaded.ValidTo.Should().NotBeNull();
    }

    [HumansFact]
    public async Task GetById_ReturnsReadOnlyRow()
    {
        var assignment = await SeedAssignmentAsync(
            Guid.NewGuid(), RoleNames.Admin,
            _clock.GetCurrentInstant() - Duration.FromDays(1), null);

        var result = await _repo.GetByIdAsync(assignment.Id);

        result.Should().NotBeNull();
        result.Id.Should().Be(assignment.Id);
    }

    [HumansFact]
    public async Task GetByUserId_ReturnsNewestFirst()
    {
        var userId = Guid.NewGuid();
        var old = await SeedAssignmentAsync(userId, RoleNames.Board,
            _clock.GetCurrentInstant() - Duration.FromDays(100), _clock.GetCurrentInstant() - Duration.FromDays(50));
        var current = await SeedAssignmentAsync(userId, RoleNames.Admin,
            _clock.GetCurrentInstant() - Duration.FromDays(5), null);

        var result = await _repo.GetByUserIdAsync(userId);

        result.Should().HaveCount(2);
        result[0].Id.Should().Be(current.Id);
        result[1].Id.Should().Be(old.Id);
    }

    [HumansFact]
    public async Task GetFiltered_AppliesFiltersWithPaging()
    {
        var now = _clock.GetCurrentInstant();
        // Three Board, two ended (inactive), one Admin
        await SeedAssignmentAsync(Guid.NewGuid(), RoleNames.Board, now - Duration.FromDays(10), null);
        await SeedAssignmentAsync(Guid.NewGuid(), RoleNames.Board, now - Duration.FromDays(20), null);
        await SeedAssignmentAsync(Guid.NewGuid(), RoleNames.Board, now - Duration.FromDays(100), now - Duration.FromDays(50));
        await SeedAssignmentAsync(Guid.NewGuid(), RoleNames.Admin, now - Duration.FromDays(1), null);

        var (items, total) = await _repo.GetFilteredAsync(
            [RoleNames.Board], activeOnly: true, page: 1, pageSize: 50, now);

        total.Should().Be(2);
        items.Should().HaveCount(2);
        items.All(ra => string.Equals(ra.RoleName, RoleNames.Board, StringComparison.Ordinal)).Should().BeTrue();
    }

    [HumansFact]
    public async Task HasOverlappingAssignmentAsync_OpenEnded_OverlapsAnyFutureRange()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(userId, RoleNames.Board, now - Duration.FromDays(10), null);

        var hasOverlap = await _repo.HasOverlappingAssignmentAsync(
            userId, [RoleNames.Board], now, validTo: null);

        hasOverlap.Should().BeTrue();
    }

    [HumansFact]
    public async Task HasOverlappingAssignmentAsync_BoundedRange_NoOverlapBeforeOrAfter()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(userId, RoleNames.Board,
            now - Duration.FromDays(30), now - Duration.FromDays(10));

        var before = await _repo.HasOverlappingAssignmentAsync(
            userId, [RoleNames.Board],
            now - Duration.FromDays(40), validTo: now - Duration.FromDays(35));
        var after = await _repo.HasOverlappingAssignmentAsync(
            userId, [RoleNames.Board],
            now - Duration.FromDays(5), validTo: now);

        before.Should().BeFalse();
        after.Should().BeFalse();
    }

    [HumansFact]
    public async Task HasOverlappingAssignment_EndedRow_NoOverlap()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(userId, RoleNames.Board,
            now - Duration.FromDays(20), now - Duration.FromDays(10));

        var hasOverlap = await _repo.HasOverlappingAssignmentAsync(
            userId, [RoleNames.Board], now, validTo: null);

        hasOverlap.Should().BeFalse();
    }

    [HumansFact]
    public async Task HasOverlappingAssignment_NotYetStarted_Overlaps()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(userId, RoleNames.Board, now + Duration.FromDays(10), null);

        var hasOverlap = await _repo.HasOverlappingAssignmentAsync(
            userId, [RoleNames.Board], now, validTo: null);

        hasOverlap.Should().BeTrue();
    }

    [HumansFact]
    public async Task HasOverlappingAssignmentAsync_OtherRole_DoesNotOverlap()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(userId, RoleNames.Admin, now - Duration.FromDays(5), null);

        var hasOverlap = await _repo.HasOverlappingAssignmentAsync(
            userId, [RoleNames.Board], now, validTo: null);

        hasOverlap.Should().BeFalse();
    }

    [HumansFact]
    public async Task HasActiveRoleAsync_ReturnsTrueForActiveAssignment()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(userId, RoleNames.Admin, now - Duration.FromDays(1), null);

        var result = await _repo.HasActiveRoleAsync(userId, [RoleNames.Admin], now);

        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task HasActiveRoleAsync_ReturnsFalseForEndedAssignment()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        await SeedAssignmentAsync(userId, RoleNames.Admin,
            now - Duration.FromDays(10), now - Duration.FromDays(1));

        var result = await _repo.HasActiveRoleAsync(userId, [RoleNames.Admin], now);

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task GetActiveForUserForMutationAsync_ReturnsOnlyActive_Tracked()
    {
        var userId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();
        var active1 = await SeedAssignmentAsync(userId, RoleNames.Board, now - Duration.FromDays(5), null);
        var active2 = await SeedAssignmentAsync(userId, RoleNames.Admin, now - Duration.FromDays(3), null);
        await SeedAssignmentAsync(userId, TeamsRoles.TeamsAdmin,
            now - Duration.FromDays(100), now - Duration.FromDays(50));

        var result = await _repo.GetActiveForUserForMutationAsync(userId, now);

        result.Should().HaveCount(2);
        result.Select(r => r.Id).Should().Contain([active1.Id, active2.Id]);

        foreach (var ra in result)
        {
            ra.ValidTo = now;
        }
        await _repo.UpdateManyAsync(result);

        var reloaded = await _dbContext.SystemRoles.AsNoTracking().Where(r => r.UserId == userId).ToListAsync();
        reloaded.All(r => r.ValidTo.HasValue).Should().BeTrue();
    }

    private async Task<SystemRole> SeedAssignmentAsync(Guid userId, string roleName, Instant validFrom, Instant? validTo)
    {
        var ra = new SystemRole
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            RoleName = roleName,
            ValidFrom = validFrom,
            ValidTo = validTo,
            CreatedAt = validFrom,
            CreatedByUserId = Guid.NewGuid(),
        };
        _dbContext.SystemRoles.Add(ra);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
        return ra;
    }
}
