using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using Humans.Users.Tests.Infrastructure;
using Humans.Users.Data.Repositories;
using Humans.Users.Contracts;
using Humans.Users.Data;

namespace Humans.Users.Tests.Repositories;

public sealed class UserRepositoryProfileTests : IDisposable
{
    private readonly UsersDbContext _dbContext;
    private readonly FakeClock _clock;
    private readonly UserRepository _repo;

    public UserRepositoryProfileTests()
    {
        var options = TestDbOptions.InMemory<UsersDbContext>();
        _dbContext = new UsersDbContext(options);
        _clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 12, 0));
        _repo = new UserRepository(new TestDbContextFactory(options), _clock);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    [HumansFact]
    public async Task AddAsync_Names_WritesToUser()
    {
        var user = await SeedUserAsync();

        await _repo.AddAsync(NewProfile(user.Id), CancellationToken.None, new UserNames("Burner", "First", "Last"));

        var reloaded = await ReloadUserAsync(user.Id);
        (reloaded.BurnerName, reloaded.FirstName, reloaded.LastName).Should().Be(("Burner", "First", "Last"));
        reloaded.State.Should().Be(UserState.Active);
    }

    [HumansFact]
    public async Task UpdateAsync_NamesGiven_WritesOnlyThose()
    {
        var user = await SeedUserAsync();
        var profile = NewProfile(user.Id);
        await _repo.AddAsync(profile, CancellationToken.None, new UserNames("Old", "First", "Last"));
        var detached = await _dbContext.Profiles.AsNoTracking().SingleAsync(p => p.Id == profile.Id);

        // A save that carries no names, such as medical conditions.
        await _repo.UpdateAsync(detached);
        (await ReloadUserAsync(user.Id)).BurnerName.Should().Be("Old");

        await _repo.UpdateAsync(detached, names: new UserNames("New", "", "Last"));

        var reloaded = await ReloadUserAsync(user.Id);
        (reloaded.BurnerName, reloaded.FirstName).Should().Be(("New", ""));
        reloaded.State.Should().Be(UserState.Active, "a name write never demotes");
    }

    [HumansFact(Timeout = 10000)]
    public async Task UpdateAsync_CvChanges_SyncsEntries()
    {
        var user = await SeedUserAsync(UserState.Active);
        var profile = NewProfile(user.Id);
        _dbContext.Profiles.Add(profile);
        var keepId = Guid.NewGuid();
        var removeId = Guid.NewGuid();
        var now = _clock.GetCurrentInstant();

        await _dbContext.VolunteerHistoryEntries.AddRangeAsync(
            new VolunteerHistoryEntry
            {
                Id = keepId,
                UserId = user.Id,
                Date = new LocalDate(2024, 3, 1),
                EventName = "Keep me",
                Description = "Old desc",
                CreatedAt = now,
                UpdatedAt = now,
            },
            new VolunteerHistoryEntry
            {
                Id = removeId,
                UserId = user.Id,
                Date = new LocalDate(2024, 4, 1),
                EventName = "Remove me",
                Description = null,
                CreatedAt = now,
                UpdatedAt = now,
            });
        await _dbContext.SaveChangesAsync();

        // Advance clock so UpdatedAt on the updated entry differs from CreatedAt
        _clock.AdvanceSeconds(60);
        var afterAdvance = _clock.GetCurrentInstant();

        // Keep one (new description), add one, remove "Remove me".
        var newEntries = new List<CvEntry>
        {
            new(keepId, new LocalDate(2024, 3, 1), "Keep me", "New desc"),
            new(Guid.Empty, new LocalDate(2024, 5, 1), "Add me", null),
        };
        await _repo.UpdateAsync(profile, CancellationToken.None, newEntries);

        // AsNoTracking, so the query hits the in-memory store rather than returning stale
        // entities from _dbContext's identity map.
        var persisted = await _dbContext.VolunteerHistoryEntries
            .AsNoTracking()
            .Where(v => v.UserId == user.Id)
            .OrderBy(v => v.Date)
            .ToListAsync();

        persisted.Should().HaveCount(2);

        // "Keep me" is updated with new description; "Remove me" is gone.
        // Id is preserved across the update.
        persisted[0].Id.Should().Be(keepId);
        persisted[0].EventName.Should().Be("Keep me");
        persisted[0].Description.Should().Be("New desc");
        persisted[0].UpdatedAt.Should().Be(afterAdvance);

        // "Add me" is new — fresh Id, not Guid.Empty
        persisted[1].Id.Should().NotBe(Guid.Empty);
        persisted[1].EventName.Should().Be("Add me");
        persisted[1].Description.Should().BeNull();
        persisted[1].CreatedAt.Should().Be(afterAdvance);
        persisted[1].UpdatedAt.Should().Be(afterAdvance);
    }

    [HumansFact]
    public async Task UpdateAsync_CvUnchanged_KeepsUpdatedAt()
    {
        var user = await SeedUserAsync(UserState.Active);
        var profile = NewProfile(user.Id);
        _dbContext.Profiles.Add(profile);
        var entryId = Guid.NewGuid();
        var seededAt = _clock.GetCurrentInstant();

        await _dbContext.VolunteerHistoryEntries.AddAsync(new VolunteerHistoryEntry
        {
            Id = entryId,
            UserId = user.Id,
            Date = new LocalDate(2024, 3, 1),
            EventName = "Keep me",
            Description = "unchanged",
            CreatedAt = seededAt,
            UpdatedAt = seededAt,
        });
        await _dbContext.SaveChangesAsync();

        // Advance the clock — if UpdatedAt were bumped unconditionally, we'd see the new time.
        _clock.AdvanceSeconds(60);

        var entries = new List<CvEntry>
        {
            new(entryId, new LocalDate(2024, 3, 1), "Keep me", "unchanged"),
        };
        await _repo.UpdateAsync(profile, CancellationToken.None, entries);

        var persisted = await _dbContext.VolunteerHistoryEntries
            .AsNoTracking()
            .Where(v => v.UserId == user.Id)
            .SingleAsync();
        persisted.UpdatedAt.Should().Be(seededAt);
    }

    [HumansFact]
    public async Task UpdateAsync_CvEntryEdited_KeepsIdCreatedAt()
    {
        // The whole point of Id-keyed reconcile: editing Date or EventName
        // must update the existing row in place, not delete-and-insert (which
        // would lose Id and CreatedAt).
        var user = await SeedUserAsync(UserState.Active);
        var profile = NewProfile(user.Id);
        _dbContext.Profiles.Add(profile);
        var entryId = Guid.NewGuid();
        var createdAt = _clock.GetCurrentInstant();

        await _dbContext.VolunteerHistoryEntries.AddAsync(new VolunteerHistoryEntry
        {
            Id = entryId,
            UserId = user.Id,
            Date = new LocalDate(2024, 3, 1),
            EventName = "Original Name",
            Description = "desc",
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
        });
        await _dbContext.SaveChangesAsync();

        _clock.AdvanceSeconds(60);
        var afterAdvance = _clock.GetCurrentInstant();

        // Mutate both Date and EventName but keep Id
        var entries = new List<CvEntry>
        {
            new(entryId, new LocalDate(2024, 6, 15), "Renamed Event", "desc"),
        };
        await _repo.UpdateAsync(profile, CancellationToken.None, entries);

        var persisted = await _dbContext.VolunteerHistoryEntries
            .AsNoTracking()
            .Where(v => v.UserId == user.Id)
            .SingleAsync();

        // Same row — Id and CreatedAt preserved
        persisted.Id.Should().Be(entryId);
        persisted.CreatedAt.Should().Be(createdAt);
        // New field values, UpdatedAt bumped
        persisted.Date.Should().Be(new LocalDate(2024, 6, 15));
        persisted.EventName.Should().Be("Renamed Event");
        persisted.UpdatedAt.Should().Be(afterAdvance);
    }

    [HumansFact]
    public async Task SuspendManyAsync_RejectedRow_NotReported()
    {
        // Rejected has no edge to Suspended. The caller notifies and audits off the returned set,
        // so an unmoved row must not appear in it.
        var rejected = await SeedUserAsync(UserState.Rejected);
        var active = await SeedUserAsync(UserState.Active);
        var rejectedProfile = NewProfile(rejected.Id);
        _dbContext.Profiles.Add(rejectedProfile);
        _dbContext.Profiles.Add(NewProfile(active.Id));
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var suspended = await _repo.SuspendManyAsync(
            [rejected.Id, active.Id]);

        suspended.Should().BeEquivalentTo([active.Id]);
        var stillRejected = await _dbContext.Users
            .AsNoTracking()
            .FirstAsync(u => u.Id == rejected.Id);
        stillRejected.State.Should().Be(UserState.Rejected);
    }

    [HumansFact]
    public async Task SetSuspensionAsync_Suspend_KeepsAdminNotes()
    {
        // AdminNotes is a general-purpose field admins own. The suspension reason lives in the
        // audit log and the notification, so suspending must not overwrite what is there.
        var user = await SeedUserAsync(UserState.Active);
        var profile = NewProfile(user.Id);
        profile.AdminNotes = "Prefers email contact";
        _dbContext.Profiles.Add(profile);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
        var profileUpdatedAt = profile.UpdatedAt;

        await _repo.SetSuspensionAsync(
            user.Id, suspended: true, adminSuspension: true);

        var persistedUser = await _dbContext.Users
            .AsNoTracking()
            .FirstAsync(u => u.Id == user.Id);
        var persistedProfile = await _dbContext.Profiles
            .AsNoTracking()
            .FirstAsync(p => p.UserId == user.Id);
        persistedUser.State.Should().Be(UserState.AdminSuspended);
        persistedProfile.AdminNotes.Should().Be("Prefers email contact");
        persistedProfile.UpdatedAt.Should().Be(profileUpdatedAt);
    }

    [HumansFact]
    public async Task AnonymizeForDeletionByUserIdAsync_BurnerName_IsCleared()
    {
        var user = await SeedUserAsync(UserState.Active);
        await _repo.AddAsync(
            NewProfile(user.Id), CancellationToken.None, new UserNames("Burner", "First", "Last"));

        await _repo.AnonymizeForDeletionByUserIdAsync(user.Id);

        var reloaded = await ReloadUserAsync(user.Id);
        reloaded.BurnerName.Should().BeEmpty();
        reloaded.FirstName.Should().Be("Deleted");
        reloaded.LastName.Should().Be("User");
    }

    [HumansFact]
    public async Task SetSuspensionAsync_ErasedUser_LeavesRowUntouched()
    {
        var user = await SeedUserAsync(UserState.Deleted);

        var moved = await _repo.SetSuspensionAsync(user.Id, suspended: true, adminSuspension: true);

        moved.Should().BeFalse();
        (await ReloadUserAsync(user.Id)).State.Should().Be(UserState.Deleted);
    }

    [HumansFact]
    public async Task SetRejectedAsync_ErasedUser_LeavesRowUntouched()
    {
        var user = await SeedUserAsync(UserState.Deleted);

        (await _repo.SetRejectedAsync(user.Id)).Should().BeFalse();

        (await ReloadUserAsync(user.Id)).State.Should().Be(UserState.Deleted);
    }

    [HumansFact]
    public async Task SetDeletionPendingAsync_ActiveUser_StoresStateWithDates()
    {
        var user = await SeedUserAsync(UserState.Active);
        var now = _clock.GetCurrentInstant();

        (await _repo.SetDeletionPendingAsync(user.Id, now, now.Plus(Duration.FromDays(30)), eligibleAfter: null))
            .Should().BeTrue();

        var reloaded = await ReloadUserAsync(user.Id);
        reloaded.State.Should().Be(UserState.DeletePending);
        reloaded.DeletionRequestedAt.Should().Be(now);
    }

    [HumansFact]
    public async Task SetDeletionPendingAsync_MergedUser_LeavesRowUntouched()
    {
        var user = await SeedUserAsync(UserState.Merged);
        var now = _clock.GetCurrentInstant();

        (await _repo.SetDeletionPendingAsync(user.Id, now, now, eligibleAfter: null)).Should().BeFalse();

        var reloaded = await ReloadUserAsync(user.Id);
        reloaded.State.Should().Be(UserState.Merged);
        reloaded.DeletionRequestedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task ClearDeletionAsync_NamedPendingUser_RestoresActive()
    {
        var user = await SeedUserAsync();
        await _repo.AddAsync(NewProfile(user.Id), CancellationToken.None, new UserNames("Burner", "First", "Last"));
        var now = _clock.GetCurrentInstant();
        await _repo.SetDeletionPendingAsync(user.Id, now, now.Plus(Duration.FromDays(30)), eligibleAfter: null);

        (await _repo.ClearDeletionAsync(user.Id)).Should().BeTrue();

        var reloaded = await ReloadUserAsync(user.Id);
        reloaded.State.Should().Be(UserState.Active);
        reloaded.DeletionRequestedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task ClearDeletionAsync_ErasedUser_LeavesRowUntouched()
    {
        var user = await SeedUserAsync(UserState.Deleted);

        (await _repo.ClearDeletionAsync(user.Id)).Should().BeFalse();

        (await ReloadUserAsync(user.Id)).State.Should().Be(UserState.Deleted);
    }

    [HumansFact]
    public async Task UpdateAsync_NamedSuspendedUser_StaysSuspended()
    {
        var user = await SeedUserAsync(UserState.Suspended);
        var profile = NewProfile(user.Id);
        _dbContext.Profiles.Add(profile);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        await _repo.UpdateAsync(profile, names: new UserNames("Burner", "First", "Last"));

        (await ReloadUserAsync(user.Id)).State.Should().Be(UserState.Suspended);
    }

    private async Task<User> ReloadUserAsync(Guid userId)
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Users.AsNoTracking()
            .SingleAsync(u => u.Id == userId);
    }

    [HumansFact]
    public async Task EraseProfileExtrasForUserAsync_ErasesMedicalConditions()
    {
        var user = await SeedUserAsync(UserState.Active);
        var profile = NewProfile(user.Id);
        profile.MedicalConditions = "Epilepsy";
        _dbContext.Profiles.Add(profile);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        await _repo.EraseProfileExtrasForUserAsync(user.Id);

        var erased = await _dbContext.Profiles.AsNoTracking().SingleAsync(p => p.Id == profile.Id);
        erased.MedicalConditions.Should().BeNull();
    }

    [HumansFact]
    public async Task NewChildRows_CarryTheOwningUserId()
    {
        var user = await SeedUserAsync(UserState.Active);
        var profile = NewProfile(user.Id);
        _dbContext.Profiles.Add(profile);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        await _repo.ReplaceLanguagesAsync(user.Id,
            [new ProfileLanguage { Id = Guid.NewGuid(), UserId = user.Id, LanguageCode = "es" }]);
        var detached = await _dbContext.Profiles.AsNoTracking().SingleAsync(p => p.Id == profile.Id);
        await _repo.UpdateAsync(detached, CancellationToken.None, [new CvEntry(Guid.Empty, new LocalDate(2025, 7, 1), "Nowhere", null)]);

        (await _dbContext.ProfileLanguages.AsNoTracking().SingleAsync()).UserId.Should().Be(user.Id);
        (await _dbContext.VolunteerHistoryEntries.AsNoTracking().SingleAsync()).UserId.Should().Be(user.Id);
    }

    private async Task<User> SeedUserAsync(UserState state = UserState.Bare)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            UserName = $"user-{Guid.NewGuid():N}@example.com",
            Email = $"user-{Guid.NewGuid():N}@example.com",
            DisplayName = "Seeded User",
            CreatedAt = _clock.GetCurrentInstant(),
            State = state,
        };
        _dbContext.Users.Add(user);
        await _dbContext.SaveChangesAsync();
        return user;
    }

    private Profile NewProfile(Guid userId)
    {
        var now = _clock.GetCurrentInstant();
        return new Profile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }
}
