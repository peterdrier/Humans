using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Email.Contracts;
using Microsoft.Extensions.Options;
using Humans.Base.Interfaces;
using Humans.Base.Extensions;
using Humans.Users.Services;
using Humans.Users.Tests.Infrastructure;
using Humans.Users.Data.Repositories;
using Humans.Users.Data;
using NodaTime;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using Humans.Users.Contracts;

using Humans.Users.Helpers;

namespace Humans.Users.Tests.Services.Users;

public sealed class UserServiceProfileOnboardingMutationTests : ServiceTestHarness
{
    private readonly UserService _service;
    private readonly IFileStorage _fileStorage = Substitute.For<IFileStorage>();

    public UserServiceProfileOnboardingMutationTests()
    {
        var userRepository = new UserRepository(DbFactory, Clock);
        _service = new UserService(
            userRepository,
            _fileStorage,
            Clock,
            NullLogger<UserService>.Instance, AuditLog);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordLogin_MetadataFails_DoesNotBlockSignIn(bool cancelled)
    {
        var userId = Guid.NewGuid();
        using var request = new CancellationTokenSource();
        if (cancelled) await request.CancelAsync();
        var repository = Substitute.For<IUserRepository>();
        var failure = cancelled
            ? (Exception)new OperationCanceledException(request.Token)
            : new IOException("Last-login write unavailable");
        repository.SetLastSignInAsync(userId, Arg.Any<Instant>(), request.Token)
            .Returns(Task.FromException<bool>(failure));
        var service = new UserService(repository, _fileStorage, Clock,
            NullLogger<UserService>.Instance, AuditLog);

        var record = () => service.RecordSignInAsync(userId, request.Token);

        if (cancelled)
            await record.Should().ThrowAsync<OperationCanceledException>();
        else
            await record.Should().NotThrowAsync();
    }

    public static Xunit.TheoryData<string, string, bool, bool, string> ExpectedRefusals => new()
    {
        { "invalid", "invalid", true, false, "Validation_EmailAddress" },
        { "overlong", new string('a', 245) + "@example.com", true, false, "Validation_EmailAddress" },
        { "duplicate", "held@example.com", true, true, "Users_Profile_EmailAlreadyAdded" },
        { "missing", "held@example.com", false, false, "Users_EmailUpdate_AccountUnavailable" },
    };

    [HumansTheory]
    [Xunit.MemberData(nameof(ExpectedRefusals))]
    public async Task AddUserEmailAsync_ExpectedRefusal_DoesNotAddRow(
        string kind, string email, bool userExists, bool addressHeld, string errorKey)
    {
        var userId = Guid.NewGuid();
        var repository = Substitute.For<IUserRepository>();
        if (userExists)
            repository.GetByIdAsync(userId, Arg.Any<CancellationToken>()).Returns(new User { Id = userId });
        repository.GetUserEmailsByAddressAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(addressHeld
                ? [new UserEmail { Id = Guid.NewGuid(), UserId = userId, Email = "held@example.com" }]
                : []);
        var service = new UserService(repository, _fileStorage, Clock, NullLogger<UserService>.Instance, AuditLog);

        var result = await service.AddUserEmailAsync(userId,
            new UserEmailAddCommand(email, IsVerified: true));

        result.ErrorKey.Should().Be(errorKey, because: kind);
        result.Added.Should().BeFalse();
        result.EmailId.Should().Be(Guid.Empty);
        await repository.DidNotReceive().AddUserEmailAsync(Arg.Any<UserEmail>(), Arg.Any<CancellationToken>());
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddUserEmailAsync_VerifiedOnOtherUser_ReturnsRefusal(bool verified)
    {
        var userId = Guid.NewGuid();
        var repository = Substitute.For<IUserRepository>();
        repository.GetByIdAsync(userId, Arg.Any<CancellationToken>()).Returns(new User { Id = userId });
        repository.GetUserEmailsByAddressAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns([new UserEmail { Id = Guid.NewGuid(), UserId = Guid.NewGuid(), Email = "held@example.com", IsVerified = true }]);
        var service = new UserService(repository, _fileStorage, Clock, NullLogger<UserService>.Instance, AuditLog);

        var result = await service.AddUserEmailAsync(userId,
            new UserEmailAddCommand("held@example.com", IsVerified: verified));

        if (verified)
        {
            result.ErrorKey.Should().Be("Users_Profile_EmailVerifiedOnAnotherAccount");
            result.Added.Should().BeFalse();
            await repository.DidNotReceive().AddUserEmailAsync(Arg.Any<UserEmail>(), Arg.Any<CancellationToken>());
        }
        else
        {
            result.ErrorKey.Should().BeNull();
            result.Added.Should().BeTrue();
            result.IsConflict.Should().BeTrue();
            await repository.Received(1).AddUserEmailAsync(
                Arg.Is<UserEmail>(e => e.UserId == userId && !e.IsVerified), Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddUserEmailAsync_StoredLengthLimit_AcceptsTrimmedBoundary(bool padded)
    {
        var userId = Guid.NewGuid();
        SeedUser(userId);
        await Db.SaveChangesAsync();
        var email = new string('a', 244) + "@example.com";

        var result = await _service.AddUserEmailAsync(userId,
            new UserEmailAddCommand(padded ? $"  {email}  " : email, IsVerified: true));

        result.Added.Should().BeTrue();
        result.ErrorKey.Should().BeNull();
        var row = await Db.UserEmails.AsNoTracking().SingleAsync(e => e.Id == result.EmailId);
        row.Email.Should().Be(email).And.HaveLength(256);
    }

    [HumansTheory]
    [InlineData("unverified-primary")]
    [InlineData("missing-primary")]
    [InlineData("missing-visibility")]
    public async Task UpdateUserEmailAsync_ExpectedRefusal_PreservesEmailFlags(string refusal)
    {
        var userId = Guid.NewGuid();
        var rowId = Guid.NewGuid();
        SeedUser(userId);
        Db.UserEmails.Add(new UserEmail
        {
            Id = rowId,
            UserId = userId,
            Email = "unverified@example.com",
            IsVerified = false,
            IsPrimary = false,
        });
        await Db.SaveChangesAsync();
        var targetId = string.Equals(refusal, "unverified-primary", StringComparison.Ordinal) ? rowId : Guid.NewGuid();
        var command = string.Equals(refusal, "missing-visibility", StringComparison.Ordinal)
            ? new UserEmailUpdateCommand(ChangeVisibility: true, Visibility: ContactFieldVisibility.AllActiveProfiles)
            : new UserEmailUpdateCommand(Primary: UserEmailPrimaryChange.MakePrimary);
        var update = () => _service.UpdateUserEmailAsync(userId, targetId, command);

        var result = await update();
        var expectedKey = string.Equals(refusal, "unverified-primary", StringComparison.Ordinal)
            ? "Users_EmailUpdate_UnverifiedTarget" : "Users_EmailUpdate_NotFound";
        result.Should().Be(new UpdateEmailResult(false, expectedKey));
        var row = await Db.UserEmails.AsNoTracking().SingleAsync(e => e.Id == rowId);
        row.IsPrimary.Should().BeFalse();
        row.Visibility.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContributeForUserAsync_OAuthKey_ComesFromProviderColumn(
        bool hasDeletionHold)
    {
        // The JSON key stays "IsOAuth" per memory/code/no-rename-serialized-fields.md
        // (exports are JSON files users download). The value sources from
        // (Provider != null), not IsGoogle.
        var userId = Guid.NewGuid();
        var accountUser = SeedUser(userId);
        Db.UserEmails.Add(new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Email = "g@example.com",
            IsVerified = true,
            IsPrimary = true,
            Provider = "Google",
            ProviderKey = "sub-1",
        });
        accountUser.State = hasDeletionHold ? UserState.DeletePending : UserState.Bare;
        var arrival = Clock.GetCurrentInstant();
        accountUser.DeletionRequestedAt = hasDeletionHold ? arrival : null;
        accountUser.DeletionScheduledFor = hasDeletionHold ? arrival + Duration.FromDays(30) : null;
        accountUser.DeletionEligibleAfter = hasDeletionHold ? arrival + Duration.FromDays(60) : null;
        await Db.SaveChangesAsync();

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);

        slices.Select(s => s.SectionName).Should().Contain([
            UserService.Account,
            UserService.Profile,
            UserService.ContactFields,
            UserService.UserEmails,
            UserService.VolunteerHistory,
            UserService.Languages,
        ]);
        System.Text.Json.JsonSerializer.Serialize(slices.Single(s =>
            string.Equals(s.SectionName, UserService.MergedProfiles, StringComparison.Ordinal)).Data)
            .Should().Be("[]");
        var userEmailsSlice = slices.Single(s =>
            string.Equals(s.SectionName, UserService.UserEmails, StringComparison.Ordinal));
        var json = System.Text.Json.JsonSerializer.Serialize(userEmailsSlice.Data);
        json.Should().Contain("\"IsOAuth\":true");
        json.Should().Contain("\"IsNotificationTarget\":true");
        json.Should().NotContain("\"IsPrimary\":");

        var accountSlice = slices.Single(s =>
            string.Equals(s.SectionName, UserService.Account, StringComparison.Ordinal));
        var accountJson = System.Text.Json.JsonSerializer.Serialize(accountSlice.Data);
        accountJson.Should().Contain("\"Email\":\"g@example.com\"");
        using var accountData = System.Text.Json.JsonDocument.Parse(accountJson);
        accountData.RootElement.GetProperty("State").GetString().Should().Be(accountUser.State.ToString());
        accountData.RootElement.GetProperty("DeletionEligibleAfter").GetString()
            .Should().Be(accountUser.DeletionEligibleAfter.ToIso8601());
        accountData.RootElement.GetProperty("DeletionScheduledFor").GetString()
            .Should().Be(accountUser.DeletionScheduledFor.ToIso8601());


    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContributeForUserAsync_ExportsRetainedProfilesAcrossMergeChain(bool requestArchivedId)
    {
        var oldestId = Guid.NewGuid();
        var archivedId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var unrelatedId = Guid.NewGuid();
        foreach (var id in new[] { oldestId, archivedId, survivorId, unrelatedId })
        {
            await SeedUserWithProfileAsync(id);
            var profile = await Db.Profiles.SingleAsync(p => p.UserId == id);
            profile.MedicalConditions = $"Health {id}";
        }
        await Db.SaveChangesAsync();
        foreach (var (source, target) in new[] { (oldestId, archivedId), (archivedId, survivorId) })
        {
            await _service.ReassignAsync(source, target, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);
            await _service.AnonymizeForMergeAsync(source, target, Clock.GetCurrentInstant());
        }

        var slices = await _service.ContributeForUserAsync(requestArchivedId ? oldestId : survivorId, CancellationToken.None);

        var mergedSlice = slices.Single(s => string.Equals(s.SectionName, UserService.MergedProfiles, StringComparison.Ordinal));
        using var mergedJson = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(mergedSlice.Data));
        var profiles = mergedJson.RootElement.EnumerateArray()
            .ToDictionary(p => p.GetProperty("UserId").GetGuid(), p => p.GetProperty("Profile"));
        profiles.Keys.Should().BeEquivalentTo([oldestId, archivedId]);
        foreach (var id in new[] { oldestId, archivedId })
        {
            profiles[id].GetProperty("MedicalConditions").GetString().Should().Be($"Health {id}");
        }
        using var currentJson = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
            slices.Single(s => string.Equals(s.SectionName, UserService.Profile, StringComparison.Ordinal)).Data));
        currentJson.RootElement.GetProperty("MedicalConditions").GetString().Should().Be($"Health {survivorId}");
    }

    [HumansFact]
    public async Task ContributeForUserAsync_Emails_OmitRetiredGoogleState()
    {
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        SeedUser(userId);
        SeedUser(otherUserId);
        var createdAt = Clock.GetCurrentInstant();
        await Db.UserEmails.AddRangeAsync([
            new UserEmail
            {
                Id = Guid.NewGuid(), UserId = userId, Email = "google@example.com",
                IsVerified = true, IsPrimary = true, CreatedAt = createdAt,
                UpdatedAt = createdAt.Plus(Duration.FromHours(2)),
                VerificationSentAt = createdAt.Plus(Duration.FromHours(1)),
            },
            new UserEmail
            {
                Id = Guid.NewGuid(), UserId = userId, Email = "manual@example.com",
                CreatedAt = createdAt, UpdatedAt = createdAt,
            },
            new UserEmail
            {
                Id = Guid.NewGuid(), UserId = otherUserId, Email = "other@example.com",
                CreatedAt = createdAt, UpdatedAt = createdAt,
            }]);
        await Db.SaveChangesAsync();

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);
        var slice = slices.Single(s => string.Equals(s.SectionName, UserService.UserEmails, StringComparison.Ordinal));
        using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(slice.Data));
        var emails = json.RootElement.EnumerateArray().ToList();
        emails.Should().HaveCount(2);
        var google = emails.Single(e => string.Equals(e.GetProperty("Email").GetString(), "google@example.com", StringComparison.Ordinal));
        google.TryGetProperty("IsGoogle", out _).Should().BeFalse();
        google.TryGetProperty("GoogleEmailStatus", out _).Should().BeFalse();
        google.GetProperty("CreatedAt").GetString().Should().Be("2026-03-01T12:00:00Z");
        google.GetProperty("UpdatedAt").GetString().Should().Be("2026-03-01T14:00:00Z");
        google.GetProperty("VerificationSentAt").GetString().Should().Be("2026-03-01T13:00:00Z");
        var manual = emails.Single(e => string.Equals(e.GetProperty("Email").GetString(), "manual@example.com", StringComparison.Ordinal));
        manual.GetProperty("VerificationSentAt").GetString().Should().BeNull();
    }

    [HumansFact]
    public async Task GetLoginUsersWithoutEmails_ReturnsUsersWithNoEmail()
    {
        var userWithEmail = SeedUser(Guid.NewGuid(), "Has Email");
        var userWithoutEmail = SeedUser(Guid.NewGuid(), "Ghost Login");
        await Db.Set<IdentityUserLogin<Guid>>().AddRangeAsync(
            new IdentityUserLogin<Guid>
            {
                UserId = userWithEmail.Id,
                LoginProvider = "Google",
                ProviderKey = "has-email-sub",
                ProviderDisplayName = "Google",
            },
            new IdentityUserLogin<Guid>
            {
                UserId = userWithoutEmail.Id,
                LoginProvider = "Google",
                ProviderKey = "ghost-sub",
                ProviderDisplayName = "Google",
            });
        Db.UserEmails.Add(new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = userWithEmail.Id,
            Email = "has-email@example.com",
            IsVerified = true,
            IsPrimary = true,
        });
        await Db.SaveChangesAsync();

        var result = await _service.GetLoginUsersWithoutEmailsAsync();

        result.Should().Equal([userWithoutEmail.Id]);
    }

    [HumansFact]
    public async Task GetAllUserInfosAsync_ReadsStoredUserStateWithoutWriting()
    {
        var userId = Guid.NewGuid();
        var user = SeedUser(userId);
        user.State = UserState.Active;
        Db.Profiles.Add(new Profile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        });
        await Db.SaveChangesAsync();

        var infos = await _service.GetAllUserInfosAsync();

        infos.Single(u => u.Id == userId).State.Should().Be(UserState.Active);
    }

    [HumansFact]
    public async Task ApplyExpiredDeletionAnonymizationAsync_RemovesUserEmailsThroughUserRepository()
    {
        var user = SeedUser(Guid.NewGuid(), "Purge Me");
        user.BurnerName = "Purge Me";
        Db.UserEmails.Add(new UserEmail
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Email = "purge-me@example.com",
            IsVerified = true,
            IsPrimary = true,
        });
        await Db.SaveChangesAsync();

        var result = await _service.ApplyExpiredDeletionAnonymizationAsync(
            user.Id);

        result.Should().BeTrue();
        var remaining = await Db.UserEmails.AsNoTracking()
            .Where(e => e.UserId == user.Id)
            .ToListAsync();
        remaining.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ApplyExpiredDeletionAnonymizationAsync_RecordsVerifiedAddressesOnly()
    {
        var user = SeedUser(Guid.NewGuid(), "Erase Me");
        AddEmail(user.Id, "Erase.Me+x@googlemail.com", verified: true);
        AddEmail(user.Id, "typed-by-anyone@example.com", verified: false);
        AddEmail(user.Id, "erase.me@nobodies.team", verified: true);
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await _service.ApplyExpiredDeletionAnonymizationAsync(user.Id, TestContext.Current.CancellationToken);

        // The verified Gmail row plus the legacy users.Email the seed sets.
        var erased = await Db.ErasedAddresses.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        erased.Select(e => Convert.ToHexString(e.Fingerprint)).Should().BeEquivalentTo(
            Convert.ToHexString(ErasedAddressFingerprint.Compute("eraseme@gmail.com")),
            Convert.ToHexString(ErasedAddressFingerprint.Compute($"test-{user.Id}@test.com")));
        erased.Should().OnlyContain(e => e.ErasedOn == Clock.GetCurrentInstant().InUtc().Date);
    }

    [HumansFact]
    public async Task ApplyExpiredDeletionAnonymizationAsync_FakeAccount_RecordsNothing()
    {
        var user = SeedUser(Guid.NewGuid(), "Demo Persona");
        user.MarkedFakeAt = Clock.GetCurrentInstant();
        AddEmail(user.Id, "demo@example.com", verified: true);
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await _service.ApplyExpiredDeletionAnonymizationAsync(user.Id, TestContext.Current.CancellationToken);

        (await Db.ErasedAddresses.AnyAsync(TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    private void AddEmail(Guid userId, string email, bool verified) =>
        Db.UserEmails.Add(new UserEmail { Id = Guid.NewGuid(), UserId = userId, Email = email, IsVerified = verified });

    [HumansFact]
    public async Task SetRejectedAsync_SetsRejectedState()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);

        var result = await _service.SetRejectedAsync(userId);

        result.Success.Should().BeTrue();
        var user = await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        user.State.Should().Be(UserState.Rejected);
    }

    [HumansFact]
    public async Task SetSuspensionAsync_UnsuspendRejected_RefusesTransition()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);
        await _service.SetRejectedAsync(userId);

        var result = await _service.SetSuspensionAsync(userId, suspended: false);

        result.ErrorKey.Should().Be(UserService.TransitionRefused);
        var user = await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        user.State.Should().Be(UserState.Rejected);
    }

    [HumansFact]
    public async Task SetRejectedAsync_MergedUser_RefusesTransition()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);
        var merged = await Db.Users.FirstAsync(u => u.Id == userId);
        merged.State = UserState.Merged;
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var result = await _service.SetRejectedAsync(userId);

        result.ErrorKey.Should().Be(UserService.TransitionRefused);
        (await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId)).State.Should().Be(UserState.Merged);
    }

    [HumansFact]
    public async Task SetSuspensionAsync_True_SetsSuspendedStateWithoutTouchingAdminNotes()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);
        var seeded = await Db.Profiles.FirstAsync(p => p.UserId == userId);
        seeded.AdminNotes = "Prefers email contact";
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var result = await _service.SetSuspensionAsync(userId, suspended: true);

        result.Success.Should().BeTrue();
        var profile = await Db.Profiles.AsNoTracking().FirstAsync(p => p.UserId == userId);
        var user = await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        user.State.Should().Be(UserState.Suspended);
        // The reason goes to the audit log and the notification, never onto the profile row.
        profile.AdminNotes.Should().Be("Prefers email contact");
    }

    [HumansFact]
    public async Task SetSuspensionAsync_AdminSuspension_SetsAdminSuspendedState()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);

        var result = await _service.SetSuspensionAsync(
            userId, suspended: true, adminSuspension: true);

        result.Success.Should().BeTrue();
        var user = await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        user.State.Should().Be(UserState.AdminSuspended);
    }

    [HumansFact]
    public async Task SetSuspensionAsync_False_RestoresActiveWhenIdentityComplete()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);
        var suspended = await Db.Users.FirstAsync(u => u.Id == userId);
        suspended.State = UserState.Suspended;
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var result = await _service.SetSuspensionAsync(userId, suspended: false);

        result.Success.Should().BeTrue();
        var fresh = await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        fresh.State.Should().Be(UserState.Active);
    }
    [HumansFact]
    public async Task SetDeletionPendingAsync_WhenUpdated_SetsDeletePendingState()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);
        var now = Clock.GetCurrentInstant();

        var result = await _service.SetDeletionPendingAsync(
            userId,
            now,
            now.Plus(Duration.FromDays(30)),
            eligibleAfter: null);

        result.Should().BeTrue();
        var user = await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        user.State.Should().Be(UserState.DeletePending);
    }

    [HumansFact]
    public async Task ClearDeletionAsync_WhenUpdated_RestoresActiveState()
    {
        var userId = Guid.NewGuid();
        await SeedUserWithProfileAsync(userId);
        var user = await Db.Users.FirstAsync(u => u.Id == userId);
        var now = Clock.GetCurrentInstant();
        user.DeletionRequestedAt = now;
        user.DeletionScheduledFor = now.Plus(Duration.FromDays(30));
        user.State = UserState.DeletePending;
        await Db.SaveChangesAsync();

        var result = await _service.ClearDeletionAsync(userId);

        result.Should().BeTrue();
        var fresh = await Db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
        fresh.State.Should().Be(UserState.Active);
    }

    [HumansFact]
    public async Task StateTransitions_NoProfile_ReturnNotFound()
    {
        (await _service.SetRejectedAsync(Guid.NewGuid())).ErrorKey.Should().Be("NotFound");
        (await _service.SetSuspensionAsync(Guid.NewGuid(), suspended: true)).ErrorKey.Should().Be("NotFound");
    }

    [HumansFact(Timeout = 5000)]
    public async Task EnsureStubProfileAsync_TwoConcurrentCallers_OnlyOneAddAsync()
    {
        var userId = Guid.NewGuid();
        SeedUser(userId);
        await Db.SaveChangesAsync();

        var fakeRepo = Substitute.For<IUserRepository>();
        Profile? stored = null;
        fakeRepo.GetByIdAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new User
            {
                Id = userId,
                DisplayName = "Test User",
                PreferredLanguage = "en",
            });
        fakeRepo.GetByUserIdAsync(userId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(stored));
        fakeRepo.When(r => r.AddAsync(Arg.Any<Profile>(), Arg.Any<CancellationToken>(), Arg.Any<UserNames?>()))
            .Do(call => stored = call.Arg<Profile>());

        var service = BuildWithUserRepository(fakeRepo);

#pragma warning disable VSTHRD003
        await Task.WhenAll(
            Task.Run(() => service.EnsureStubProfileAsync(userId)),
            Task.Run(() => service.EnsureStubProfileAsync(userId)));
#pragma warning restore VSTHRD003

        await fakeRepo.Received(1).AddAsync(Arg.Any<Profile>(), Arg.Any<CancellationToken>(), Arg.Any<UserNames?>());
    }

    [HumansFact]
    public async Task EnsureStubProfileAsync_SeededNames_CreatesActiveProfile()
    {
        var userId = Guid.NewGuid();
        SeedUser(userId);
        await Db.SaveChangesAsync();

        await _service.EnsureStubProfileAsync(userId, " Sparkle ", " Ada ", " Lovelace ");

        (await Db.Profiles.AnyAsync(p => p.UserId == userId)).Should().BeTrue();
        var user = await Db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        (user.BurnerName, user.FirstName, user.LastName).Should().Be(("Sparkle", "Ada", "Lovelace"));
        user.State.Should().Be(UserState.Active);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task MarkFakeAsync_MarkedTwice_AuditsOnce()
    {
        var userId = Guid.NewGuid();
        SeedUser(userId);
        await Db.SaveChangesAsync();
        var actorId = Guid.NewGuid();

        await _service.MarkFakeAsync(userId, actorId, "gate");
        await _service.MarkFakeAsync(userId, actorId, "gate");

        var user = await Db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.MarkedFakeAt.Should().Be(Clock.GetCurrentInstant());
        UserInfo.Create(user, [], [], profile: null).IsFake.Should().BeTrue();
        await AuditLog.Received(1).LogAsync(UsersAuditActions.AccountMarkedFake, nameof(User), userId, "gate", actorId);
        AuditLog.ReceivedCalls().Should().HaveCount(1);
    }

    [HumansFact]
    public async Task EnsureStubProfileAsync_WithoutNames_CreatesStubProfile()
    {
        var userId = Guid.NewGuid();
        SeedUser(userId);
        await Db.SaveChangesAsync();

        var actorId = Guid.NewGuid();
        AuditLog.LogAsync(UsersAuditActions.StubProfileBackfilled, nameof(User), userId,
            Arg.Any<string>(), actorId).Returns(async _ =>
            {
                (await Db.Profiles.AsNoTracking().AnyAsync(p => p.UserId == userId)).Should().BeTrue();
            });
        await _service.EnsureStubProfileAsync(userId, actorUserId: actorId);

        (await Db.Profiles.AnyAsync(p => p.UserId == userId)).Should().BeTrue();
        var user = await Db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        user.State.Should().Be(UserState.Bare);
        await AuditLog.Received(1).LogAsync(UsersAuditActions.StubProfileBackfilled, nameof(User), userId,
            Arg.Any<string>(), actorId);
        (await _service.EnsureStubProfileAsync(userId, actorUserId: actorId))
            .Should().BeFalse();
        AuditLog.ReceivedCalls().Should().HaveCount(1);
    }

    [HumansFact]
    public async Task EnsureStubProfileAsync_NoNames_KeepsUsersBurnerName()
    {
        // OAuth/import account creation seeds User.BurnerName directly, then calls
        // EnsureStubProfileAsync with no names. The stub must not wipe it.
        var userId = Guid.NewGuid();
        var user = SeedUser(userId);
        user.BurnerName = "Seeded Burner";
        await Db.SaveChangesAsync();

        await _service.EnsureStubProfileAsync(userId);

        var fresh = await Db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        fresh.BurnerName.Should().Be("Seeded Burner");
        // FirstName/LastName are still blank, so the user stays Bare, not Active.
        fresh.State.Should().Be(UserState.Bare);
    }

    [HumansFact]
    public async Task EnsureStubProfileAsync_MergedTombstone_NoOps()
    {
        var userId = Guid.NewGuid();
        var user = SeedUser(userId);
        user.MergedAt = Clock.GetCurrentInstant();
        user.State = UserState.Merged;
        await Db.SaveChangesAsync();

        await _service.EnsureStubProfileAsync(userId, actorUserId: Guid.NewGuid());

        (await Db.Profiles.AnyAsync(p => p.UserId == userId)).Should().BeFalse();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task EnsureStubProfileAsync_DeletedTombstone_NoOps()
    {
        var userId = Guid.NewGuid();
        var user = SeedUser(userId);
        user.DisplayName = "Deleted User";
        // The minted tombstone email ApplyExpiredDeletionAnonymizationAsync writes — the
        // real post-erasure shape, not the user-editable DisplayName sentinel alone.
        user.Email = $"deleted-{userId:N}@deleted.local";
        user.State = UserState.Deleted;
        await Db.SaveChangesAsync();

        await _service.EnsureStubProfileAsync(userId, actorUserId: Guid.NewGuid());

        (await Db.Profiles.AnyAsync(p => p.UserId == userId)).Should().BeFalse();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddUserEmailAsync_LegacyEmailNoRows_AddsVerifiedRow()
    {
        var userId = Guid.NewGuid();
        var user = SeedUser(userId);
        user.Email = "legacy@example.com";
        user.UserName = "legacy@example.com";
        await Db.SaveChangesAsync();

        var result = await _service.AddUserEmailAsync(
            userId,
            new UserEmailAddCommand("legacy@example.com", IsVerified: true));

        result.Added.Should().BeTrue();
        var row = await Db.UserEmails.AsNoTracking().SingleAsync(e => e.Id == result.EmailId);
        row.UserId.Should().Be(userId);
        row.Email.Should().Be("legacy@example.com");
        row.IsVerified.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData(UserState.Deleted, false, false)]
    [InlineData(UserState.Merged, true, false)]
    [InlineData(UserState.Deleted, true, true)]
    [InlineData(UserState.Merged, true, true)]
    public async Task EmailInsertion_Tombstone_DoesNotRecreatePersonalData(UserState state, bool verified, bool reconcile)
    {
        var userId = Guid.NewGuid();
        var user = SeedUser(userId);
        user.State = state;
        if (state == UserState.Deleted) user.Email = $"deleted-{userId:N}@deleted.local";
        if (state == UserState.Merged)
        {
            user.MergedAt = Clock.GetCurrentInstant();
            user.MergedToUserId = Guid.NewGuid();
        }
        await Db.SaveChangesAsync();

        if (reconcile)
        {
            Func<Task> act = () => _service.ApplyUserEmailReconcilePlanAsync(userId,
                new UserEmailReconcilePlanCommand(null, null,
                    new UserEmail { Id = Guid.NewGuid(), UserId = userId, Email = "recreated@example.com", IsVerified = verified }));
            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("Cannot reconcile email addresses for a*account.");
        }
        else
        {
            var result = await _service.AddUserEmailAsync(userId,
                new UserEmailAddCommand("recreated@example.com", IsVerified: verified));
            result.ErrorKey.Should().Be("Users_EmailUpdate_AccountUnavailable");
            result.Added.Should().BeFalse();
        }

        (await Db.UserEmails.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddEmailAsync_OverlappingRequests_CreateOneRow()
    {
        var userId = Guid.NewGuid();
        SeedUser(userId);
        await Db.SaveChangesAsync();
        var realRepository = new UserRepository(DbFactory, Clock);
        var repository = Substitute.For<IUserRepository>();
        repository.GetByIdAsync(userId, Arg.Any<CancellationToken>())
            .Returns(call => realRepository.GetByIdAsync(userId, call.Arg<CancellationToken>()));
        repository.GetUserEmailsByAddressAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                // ILike needs PostgreSQL; perform the exact-address lookup over the same stored rows.
                await using var lookup = await DbFactory.CreateDbContextAsync(call.Arg<CancellationToken>());
                var rows = await lookup.UserEmails.AsNoTracking().ToListAsync(call.Arg<CancellationToken>());
                return [.. rows.Where(email => string.Equals(email.Email, call.ArgAt<string>(0), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(email.Email, call.ArgAt<string?>(1), StringComparison.OrdinalIgnoreCase))];
            });
        repository.GetUserEmailsByUserIdAsync(userId, Arg.Any<CancellationToken>())
            .Returns(call => realRepository.GetUserEmailsByUserIdAsync(userId, call.Arg<CancellationToken>()));
        var firstInsertReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeFirstInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inserts = 0;
        repository.AddUserEmailAsync(Arg.Any<UserEmail>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (Interlocked.Increment(ref inserts) == 1)
            {
                firstInsertReached.TrySetResult();
                await resumeFirstInsert.Task.WaitAsync(TestContext.Current.CancellationToken);
            }
            await realRepository.AddUserEmailAsync(call.Arg<UserEmail>(), call.Arg<CancellationToken>());
        });
        var manager = Substitute.For<UserManager<User>>(
            Substitute.For<IUserStore<User>>(), null, null, null, null, null, null, null, null);
        manager.FindByIdAsync(userId.ToString()).Returns(new User { Id = userId });
        var emailService = Substitute.For<IEmailService>();
        var caller = new FakeCurrentUserContext();
        caller.AsUser(userId);
        UserEmailService BuildEmailService() => new(
            repository, BuildWithUserRepository(repository), manager, Clock, AuditLog, [], [],
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TestUsersEmails.Create(),
            Options.Create(new EmailSettings { BaseUrl = TestUsersEmails.BaseUrl }), emailService,
            TestUsersCaller.Create(caller), NullLogger<UserEmailService>.Instance);

        var first = BuildEmailService().AddEmailAsync(userId, "same@example.com");
        await firstInsertReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<AddEmailResult> second;
        try
        {
            second = BuildEmailService().AddEmailAsync(userId, "same@example.com");
        }
        finally
        {
            resumeFirstInsert.TrySetResult();
        }
        var results = await Task.WhenAll(first, second);

        (await Db.UserEmails.AsNoTracking().Where(email => email.UserId == userId).ToListAsync())
            .Should().ContainSingle();
        results.Should().ContainSingle(result => result.ErrorKey == null && result.Token != string.Empty);
        results.Should().ContainSingle(result => result.ErrorKey == "Users_Profile_EmailAlreadyAdded"
            && result.EmailId == Guid.Empty && result.Token == string.Empty);
        await emailService.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public Task EmailAdd_DisconnectAfterCommit_StillRepairsPrimary() => AssertDisconnectRepairsPrimaryAsync(
        targetExists: false, removing: false,
        write: async (service, userId, target, ct) =>
            (await service.AddUserEmailAsync(userId, new UserEmailAddCommand(target.Email, IsVerified: true), ct))
                .Added.Should().BeTrue());

    [HumansFact]
    public Task EmailVerify_DisconnectAfterCommit_StillRepairsPrimary() => AssertDisconnectRepairsPrimaryAsync(
        targetExists: true, removing: false,
        write: async (service, userId, target, ct) =>
            (await service.UpdateUserEmailAsync(userId, target.Id, new UserEmailUpdateCommand(MarkVerified: true), ct))
                .Succeeded.Should().BeTrue());

    [HumansFact]
    public Task EmailRemove_DisconnectAfterCommit_StillRepairsPrimary() => AssertDisconnectRepairsPrimaryAsync(
        targetExists: true, removing: true,
        write: async (service, userId, target, ct) =>
            (await service.RemoveUserEmailAsync(userId, target.Id, new UserEmailRemoveCommand(UserEmailRemovalMode.PlainEmail), ct))
                .Should().BeTrue());

    private async Task AssertDisconnectRepairsPrimaryAsync(
        bool targetExists, bool removing, Func<UserService, Guid, UserEmail, CancellationToken, Task> write)
    {
        using var request = new CancellationTokenSource();
        var userId = Guid.NewGuid();
        var target = new UserEmail { Id = Guid.NewGuid(), UserId = userId, Email = "target@example.com" };
        var survivor = new UserEmail { Id = Guid.NewGuid(), UserId = userId, Email = "survivor@example.com", IsVerified = true };
        var rows = new List<UserEmail>();
        if (targetExists) rows.Add(target);
        if (removing)
        {
            target.IsVerified = target.IsPrimary = true;
            rows.Add(survivor);
        }
        var repository = Substitute.For<IUserRepository>();
        repository.GetByIdAsync(userId, Arg.Any<CancellationToken>()).Returns(new User { Id = userId });
        repository.GetUserEmailsByAddressAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<UserEmail>>([]));
        repository.GetUserEmailForUserAsync(target.Id, userId, Arg.Any<CancellationToken>()).Returns(target);
        repository.GetUserEmailsByUserIdAsync(userId, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<UserEmail>>([.. rows]);
        });
        repository.AddUserEmailAsync(Arg.Any<UserEmail>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            call.Arg<CancellationToken>().Should().Be(request.Token);
            rows.Add(call.Arg<UserEmail>());
            await request.CancelAsync();
        });
        repository.UpdateUserEmailAsync(Arg.Any<UserEmail>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            call.Arg<CancellationToken>().Should().Be(request.Token);
            await request.CancelAsync();
        });
        repository.RemoveUserEmailAsync(Arg.Any<UserEmail>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            call.Arg<CancellationToken>().Should().Be(request.Token);
            rows.Remove(call.Arg<UserEmail>());
            await request.CancelAsync();
        });
        repository.UpdateUserEmailsAsync(Arg.Any<IReadOnlyList<UserEmail>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });
        var service = BuildWithUserRepository(repository);

        await write(service, userId, target, request.Token);

        request.IsCancellationRequested.Should().BeTrue();
        var remaining = rows.Should().ContainSingle().Which;
        remaining.IsVerified.Should().BeTrue();
        remaining.IsPrimary.Should().BeTrue();
    }

    [HumansTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ReassignAsync_CleansFoldedProfilePictureWithoutTouchingSurvivor(
        bool cleanupFails, bool targetHasProfile)
    {
        var sourceUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var sourceProfileId = await SeedUserWithProfileAsync(sourceUserId);
        Guid? targetProfileId = targetHasProfile ? await SeedUserWithProfileAsync(targetUserId) : null;
        if (!targetHasProfile)
            SeedUser(targetUserId);
        var source = await Db.Profiles.SingleAsync(p => p.Id == sourceProfileId);
        source.ProfilePictureContentType = "image/png";
        var previousKey = $"uploads/profile-pictures/{sourceProfileId}-old.png";
        source.ProfilePictureStorageKey = previousKey;
        const string survivorKey = "uploads/profile-pictures/survivor.png";
        if (targetHasProfile)
        {
            var target = await Db.Profiles.SingleAsync(p => p.Id == targetProfileId);
            target.ProfilePictureContentType = "image/png";
            target.ProfilePictureStorageKey = survivorKey;
        }
        await Db.SaveChangesAsync();
        if (cleanupFails)
            _fileStorage.DeleteAsync(previousKey, CancellationToken.None)
                .Returns(Task.FromException(new IOException("Storage unavailable")));

        await _service.ReassignAsync(sourceUserId, targetUserId, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);

        var freshSource = await Db.Profiles.AsNoTracking().SingleAsync(
            p => p.Id == sourceProfileId);
        if (targetHasProfile)
        {
            freshSource.ProfilePictureContentType.Should().BeNull();
            freshSource.ProfilePictureStorageKey.Should().BeNull();
            await _fileStorage.Received(1).DeleteAsync(previousKey, CancellationToken.None);
            var target = await Db.Profiles.AsNoTracking().SingleAsync(
                p => p.Id == targetProfileId);
            target.ProfilePictureStorageKey.Should().Be(survivorKey);
        }
        else
        {
            freshSource.ProfilePictureContentType.Should().Be("image/png");
            await _fileStorage.DidNotReceive().DeleteAsync(previousKey, Arg.Any<CancellationToken>());
        }
        await _fileStorage.DidNotReceive().DeleteAsync(survivorKey, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReassignAsync_KeptProfile_TakesMissingFields()
    {
        var sourceUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var sourceProfileId = await SeedUserWithProfileAsync(sourceUserId);
        var targetProfileId = await SeedUserWithProfileAsync(targetUserId);
        var source = await Db.Profiles.SingleAsync(p => p.Id == sourceProfileId);
        (source.Bio, source.Pronouns, source.MedicalConditions) = ("Archived bio", "they", "Archived medical");
        (source.City, source.CountryCode) = ("Madrid", "ES");
        (source.AdminNotes, source.BoardNotes) = ("Archived admin note", "Archived board note");
        source.ProfilePictureContentType = "image/png";
        var pictureKey = $"uploads/profile-pictures/{sourceProfileId}-old.png";
        source.ProfilePictureStorageKey = pictureKey;
        var target = await Db.Profiles.SingleAsync(p => p.Id == targetProfileId);
        (target.Bio, target.City, target.CountryCode, target.AdminNotes) = ("Kept bio", "Berlin", "DE", "Kept admin note");
        await Db.SaveChangesAsync();

        await _service.ReassignAsync(sourceUserId, targetUserId, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);

        var kept = await Db.Profiles.AsNoTracking().SingleAsync(p => p.Id == targetProfileId);
        // What the kept profile has wins; a place is never mixed from both.
        (kept.Bio, kept.City, kept.CountryCode).Should().Be(("Kept bio", "Berlin", "DE"));
        (kept.Pronouns, kept.MedicalConditions).Should().Be(("they", "Archived medical"));
        kept.AdminNotes.Should().Contain("Kept admin note").And.Contain("Archived admin note");
        kept.BoardNotes.Should().Be("Archived board note");
        // The picture file is still in use, by the kept profile.
        (kept.ProfilePictureContentType, kept.ProfilePictureStorageKey).Should().Be(("image/png", pictureKey));
        await _fileStorage.DidNotReceive().DeleteAsync(pictureKey, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("verification")]
    public async Task ReassignAsync_UncertainProfileFold_CleansOnlyAnUnreferencedSourcePicture(string failureStage)
    {
        var sourceUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var sourceId = await SeedUserWithProfileAsync(sourceUserId);
        var targetId = await SeedUserWithProfileAsync(targetUserId);
        var source = await Db.Profiles.SingleAsync(p => p.Id == sourceId);
        var target = await Db.Profiles.SingleAsync(p => p.Id == targetId);
        var sourceKey = $"uploads/profile-pictures/{sourceId}-old.png";
        const string targetKey = "uploads/profile-pictures/survivor.png";
        source.ProfilePictureContentType = target.ProfilePictureContentType = "image/png";
        source.ProfilePictureStorageKey = sourceKey;
        target.ProfilePictureStorageKey = targetKey;
        await Db.SaveChangesAsync();
        var failure = new IOException("Profile fold save failed");
        var options = new DbContextOptionsBuilder<UsersDbContext>(DbOptions)
            .AddInterceptors(new FailProfileFoldSave(failure, string.Equals(failureStage, "before", StringComparison.Ordinal))).Options;
        var inner = new UserRepository(new TestDbContextFactory(options), Clock);
        var repo = Substitute.For<IUserRepository>();
        repo.ReassignLoginsToUserAsync(sourceUserId, targetUserId, Arg.Any<CancellationToken>())
            .Returns(call => inner.ReassignLoginsToUserAsync(sourceUserId, targetUserId, call.Arg<CancellationToken>()));
        repo.GetByUserIdReadOnlyAsync(sourceUserId, Arg.Any<CancellationToken>())
            .Returns(call => inner.GetByUserIdReadOnlyAsync(sourceUserId, call.Arg<CancellationToken>()));
        repo.GetByUserIdReadOnlyAsync(targetUserId, Arg.Any<CancellationToken>())
            .Returns(call => inner.GetByUserIdReadOnlyAsync(targetUserId, call.Arg<CancellationToken>()));
        repo.ReassignSubAggregatesToUserAsync(sourceUserId, targetUserId, Arg.Any<Instant>(), Arg.Any<Profile?>(), Arg.Any<UserNames?>(), Arg.Any<CancellationToken>())
            .Returns(call => inner.ReassignSubAggregatesToUserAsync(sourceUserId, targetUserId, call.Arg<Instant>(), call.Arg<Profile?>(), call.Arg<UserNames?>(), call.Arg<CancellationToken>()));
        repo.GetProfilePictureLocationAsync(sourceUserId, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Should().Be(CancellationToken.None);
            return string.Equals(failureStage, "verification", StringComparison.Ordinal)
                ? Task.FromException<(string, string?)?>(new IOException("Verification unavailable"))
                : inner.GetProfilePictureLocationAsync(sourceUserId, call.Arg<CancellationToken>());
        });
        var service = new UserService(repo, _fileStorage, Clock, NullLogger<UserService>.Instance, AuditLog);

        var merge = () => service.ReassignAsync(sourceUserId, targetUserId, Guid.NewGuid(), Clock.GetCurrentInstant(), CancellationToken.None);
        (await merge.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);

        var stored = await Db.Profiles.AsNoTracking().SingleAsync(p => p.Id == sourceId);
        stored.ProfilePictureStorageKey.Should().Be(string.Equals(failureStage, "before", StringComparison.Ordinal) ? sourceKey : null);
        await _fileStorage.Received(string.Equals(failureStage, "after", StringComparison.Ordinal) ? 1 : 0).DeleteAsync(sourceKey, CancellationToken.None);
        await _fileStorage.DidNotReceive().DeleteAsync(targetKey, Arg.Any<CancellationToken>());
    }

    private sealed class FailProfileFoldSave(Exception failure, bool beforeCommit) : SaveChangesInterceptor
    {
        private bool _savingProfile;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            _savingProfile = eventData.Context!.ChangeTracker.Entries<Profile>().Any(entry => entry.State == EntityState.Modified);
            if (_savingProfile && beforeCommit) throw failure;
            return ValueTask.FromResult(result);
        }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (_savingProfile && !beforeCommit) throw failure;
            return ValueTask.FromResult(result);
        }
    }

    [HumansFact]
    public async Task AnonymizeProfileForDeletionAsync_ClearsProfilePicture()
    {
        var userId = Guid.NewGuid();
        var profileId = await SeedUserWithProfileAsync(userId);
        var profile = await Db.Profiles.FirstAsync(p => p.Id == profileId);
        profile.ProfilePictureContentType = "image/png";
        profile.ProfilePictureStorageKey = "uploads/profile-pictures/versioned.png";
        await Db.SaveChangesAsync();

        var result = await _service.AnonymizeProfileForDeletionAsync(userId);

        result.Anonymized.Should().BeTrue();

        var fresh = await Db.Profiles.AsNoTracking().SingleAsync(p => p.UserId == userId);
        fresh.ProfilePictureContentType.Should().BeNull();
        fresh.ProfilePictureStorageKey.Should().BeNull();
        var user = await Db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        (user.FirstName, user.LastName).Should().Be(("Deleted", "User"));
    }

    private async Task<Guid> SeedUserWithProfileAsync(Guid userId)
    {
        var user = SeedUser(userId);
        (user.BurnerName, user.FirstName, user.LastName) = ("Test", "First", "Last");
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CreatedAt = Clock.GetCurrentInstant(),
            UpdatedAt = Clock.GetCurrentInstant(),
        };
        Db.Profiles.Add(profile);
        await Db.SaveChangesAsync();
        return profile.Id;
    }

    private UserService BuildWithUserRepository(IUserRepository userRepository) =>
        new(
            userRepository,
            Substitute.For<IFileStorage>(),
            Clock,
            NullLogger<UserService>.Instance, AuditLog);
}
