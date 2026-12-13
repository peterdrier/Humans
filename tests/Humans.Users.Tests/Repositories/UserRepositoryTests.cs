using AwesomeAssertions;
using Xunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using Humans.Users.Tests.Infrastructure;
using Humans.Users.Data.Repositories;
using Humans.Users.Contracts;
using Humans.Users.Data;

namespace Humans.Users.Tests.Repositories;

public sealed class UserRepositoryTests : IDisposable
{
    private readonly UsersDbContext _dbContext;
    private readonly FakeClock _clock;
    private readonly UserRepository _repo;

    public UserRepositoryTests()
    {
        var options = TestDbOptions.InMemory<UsersDbContext>();
        _dbContext = new UsersDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0));
        _repo = new UserRepository(new TestDbContextFactory(options));
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    private async Task<User> SeedUserAsync(string? googleEmail = null)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            UserName = $"user-{Guid.NewGuid():N}@example.com",
            Email = $"user-{Guid.NewGuid():N}@example.com",
            DisplayName = "Seeded User",
            BurnerName = "Seeded User",
            CreatedAt = _clock.GetCurrentInstant(),
        };
        _dbContext.Users.Add(user);
        if (googleEmail is not null)
        {
            _dbContext.Entry(user).Property<string?>("GoogleEmail").CurrentValue = googleEmail;
        }
        await _dbContext.SaveChangesAsync();
        return user;
    }

    [HumansFact]
    public async Task SetLastSignInAsync_StampsLastSignInAt()
    {
        var user = await SeedUserAsync();
        var at = _clock.GetCurrentInstant();

        var result = await _repo.SetLastSignInAsync(user.Id, at);

        result.Should().BeTrue();
        _dbContext.ChangeTracker.Clear();
        var reloaded = await _dbContext.Users.SingleAsync(u => u.Id == user.Id);
        reloaded.LastSignInAt.Should().Be(at);
    }

    [HumansFact]
    public async Task SetLastSignInAsync_UnknownUser_ReturnsFalse()
    {
        var result = await _repo.SetLastSignInAsync(
            Guid.NewGuid(), _clock.GetCurrentInstant());

        result.Should().BeFalse();
    }

    [HumansFact]
    public async Task SetDeletionPendingAsync_Valid_SetsBothFields()
    {
        var user = await SeedUserAsync();
        var requested = Instant.FromUtc(2026, 4, 1, 0, 0);
        var scheduled = Instant.FromUtc(2026, 5, 1, 0, 0);

        var result = await _repo.SetDeletionPendingAsync(user.Id, requested, scheduled, null);

        result.Should().BeTrue();
        var reloaded = await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
        reloaded.DeletionRequestedAt.Should().Be(requested);
        reloaded.DeletionScheduledFor.Should().Be(scheduled);
    }

    [HumansFact]
    public async Task ClearDeletionAsync_ClearsAllDeletionFieldsIncludingEligibleAfter()
    {
        var user = await SeedUserAsync();
        user.DeletionRequestedAt = Instant.FromUtc(2026, 4, 1, 0, 0);
        user.DeletionScheduledFor = Instant.FromUtc(2026, 5, 1, 0, 0);
        user.DeletionEligibleAfter = Instant.FromUtc(2026, 6, 1, 0, 0);
        await _dbContext.SaveChangesAsync();

        var result = await _repo.ClearDeletionAsync(user.Id);

        result.Should().BeTrue();
        var reloaded = await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
        reloaded.DeletionRequestedAt.Should().BeNull();
        reloaded.DeletionScheduledFor.Should().BeNull();
        reloaded.DeletionEligibleAfter.Should().BeNull();
    }

    [HumansFact]
    public async Task ApplyExpiredDeletionAnonymizationAsync_Logins_AreRemoved()
    {
        var user = await SeedUserAsync();
        var other = await SeedUserAsync();
        AddLogin(user.Id, "Google", "fred-google-sub");
        AddLogin(user.Id, "Microsoft", "fred-ms-sub");
        AddLogin(other.Id, "Google", "other-google-sub");
        await _dbContext.SaveChangesAsync();

        var result = await _repo.ApplyExpiredDeletionAnonymizationAsync(user.Id);

        result.Should().BeTrue();
        var remaining = await _dbContext.Set<IdentityUserLogin<Guid>>().ToListAsync(TestContext.Current.CancellationToken);
        remaining.Should().ContainSingle()
            .Which.UserId.Should().Be(other.Id);
    }

    [HumansFact]
    public async Task ApplyExpiredDeletionAnonymizationAsync_NoLogins_StillAnonymizesUser()
    {
        var user = await SeedUserAsync();

        var result = await _repo.ApplyExpiredDeletionAnonymizationAsync(user.Id);

        result.Should().BeTrue();
        var stored = await _dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id, TestContext.Current.CancellationToken);
        stored.BurnerName.Should().Be(UserInfo.GdprAnonymizedBurnerName);
    }

    [HumansFact]
    public async Task ApplyExpiredDeletionAnonymizationAsync_ScrubsLegacyIdentityEmailPii()
    {
        var user = await SeedUserAsync();
        var originalEmail = user.IdentityEmailColumn;
        originalEmail.Should().NotBeNullOrEmpty();

        var result = await _repo.ApplyExpiredDeletionAnonymizationAsync(user.Id);

        result.Should().BeTrue();
        var reloaded = await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id, TestContext.Current.CancellationToken);
        reloaded.IdentityEmailColumn.Should().Be($"deleted-{user.Id:N}@deleted.local",
            "the legacy Identity email column is scrubbed to a no-PII sentinel on deletion");
        reloaded.IdentityEmailColumn.Should().NotBe(originalEmail);
        reloaded.UserName.Should().Be($"deleted-{user.Id:N}@deleted.local");
    }

    [HumansFact]
    public async Task ApplyExpiredDeletionAnonymizationAsync_PendingUser_StoresDeletedState()
    {
        var user = await SeedUserAsync();
        var now = _clock.GetCurrentInstant();
        await _repo.SetDeletionPendingAsync(user.Id, now, now, eligibleAfter: null);

        await _repo.ApplyExpiredDeletionAnonymizationAsync(user.Id);

        var reloaded = await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
        reloaded.State.Should().Be(UserState.Deleted);
        reloaded.DeletionRequestedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task AnonymizeForMergeAsync_LiveSource_StoresMergedState()
    {
        var source = await SeedUserAsync();
        var target = await SeedUserAsync();

        await _repo.AnonymizeForMergeAsync(source.Id, target.Id, _clock.GetCurrentInstant());

        (await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == source.Id)).State.Should().Be(UserState.Merged);
    }

    [HumansFact]
    public async Task AnonymizeForMergeAsync_ErasedSource_LeavesRowUntouched()
    {
        var source = await SeedUserAsync();
        source.State = UserState.Deleted;
        await _dbContext.SaveChangesAsync();
        var target = await SeedUserAsync();

        var result = await _repo.AnonymizeForMergeAsync(source.Id, target.Id, _clock.GetCurrentInstant());

        result.Should().BeFalse();
        var reloaded = await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == source.Id);
        reloaded.State.Should().Be(UserState.Deleted);
        reloaded.MergedToUserId.Should().BeNull();
        reloaded.BurnerName.Should().Be("Seeded User");
    }

    [HumansFact]
    public async Task AnonymizeForMergeAsync_ScrubsLegacyIdentityEmailPii()
    {
        var source = await SeedUserAsync();
        var target = await SeedUserAsync();
        var originalEmail = source.IdentityEmailColumn;
        originalEmail.Should().NotBeNullOrEmpty();
        var now = _clock.GetCurrentInstant();

        var result = await _repo.AnonymizeForMergeAsync(source.Id, target.Id, now);

        result.Should().BeTrue();
        var reloaded = await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == source.Id);
        reloaded.IdentityEmailColumn.Should().Be($"merged-{source.Id:N}@merged.local",
            "the legacy Identity email column is scrubbed to a no-PII sentinel on the merge tombstone");
        reloaded.IdentityEmailColumn.Should().NotBe(originalEmail);
        reloaded.UserName.Should().Be($"merged-{source.Id:N}@merged.local");
        reloaded.MergedToUserId.Should().Be(target.Id);
        reloaded.MergedAt.Should().Be(now);
    }

    [HumansFact]
    public async Task AnonymizeForMergeAsync_LocksOutTheSourceFarFuture()
    {
        var source = await SeedUserAsync();
        var target = await SeedUserAsync();

        await _repo.AnonymizeForMergeAsync(source.Id, target.Id, _clock.GetCurrentInstant());

        var reloaded = await _dbContext.Users.AsNoTracking().FirstAsync(u => u.Id == source.Id);
        reloaded.LockoutEnabled.Should().BeTrue("a merge tombstone cannot sign in");
        reloaded.LockoutEnd.Should().Be(DateTimeOffset.MaxValue);
    }

    private void AddLogin(Guid userId, string loginProvider, string providerKey)
    {
        _dbContext.Set<IdentityUserLogin<Guid>>().Add(new IdentityUserLogin<Guid>
        {
            UserId = userId,
            LoginProvider = loginProvider,
            ProviderKey = providerKey,
            ProviderDisplayName = loginProvider,
        });
    }
}
