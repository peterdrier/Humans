using AwesomeAssertions;
using Humans.Users.Services;
using NodaTime;
using Humans.Users.Contracts;
using Xunit;

namespace Humans.Users.Tests;

public class UserInfoTests
{
    private static User MinimalUser(Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        DisplayName = "Test",
        PreferredLanguage = "en",
        CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
    };

    [HumansTheory]
    [InlineData(UserState.Active, true, true, false)]
    [InlineData(UserState.Bare, true, true, true)]
    [InlineData(UserState.Suspended, true, false, false)]
    [InlineData(UserState.AdminSuspended, true, false, false)]
    [InlineData(UserState.Rejected, true, true, false)]
    [InlineData(UserState.Active, false, false, true)]
    public void ProfileReadPredicates_States_FollowBrowsingRules(
        UserState state, bool hasProfile, bool browsable, bool needsSetup)
    {
        var user = MinimalUser();
        user.State = state;
        var info = UserInfoFactory.Create(user, [], [], hasProfile ? NamedProfile(user.Id) : null, [], [], []);

        info.IsProfileBrowsable.Should().Be(browsable);
        info.NeedsProfileSetup.Should().Be(needsSetup);
    }

    // User.BurnerName is the sole source: no Profile.BurnerName or legacy-DisplayName fallback.

    [HumansFact]
    public void BurnerName_Set_ReadsUserColumn()
    {
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.BurnerName = "From User";

        var info = UserInfoFactory.Create(
            user, [], [], NamedProfile(userId), [], [], []);

        info.BurnerName.Should().Be("From User");
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BurnerName_UserColumnBlank_SkipsProfile(string? userBurnerName)
    {
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.BurnerName = userBurnerName;

        var info = UserInfoFactory.Create(
            user, [], [], NamedProfile(userId), [], [], []);

        info.BurnerName.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("Old name")]
    [InlineData(UserInfo.GdprAnonymizedBurnerName)]
    public void BurnerName_Blank_SkipsDisplayName(string legacyName)
    {
        // Neither an ordinary name nor the old erasure sentinel supplies BurnerName.
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.DisplayName = legacyName;
        user.BurnerName = null;

        var info = UserInfoFactory.Create(
            user, [], [], profile: null, [], [], []);

        info.BurnerName.Should().BeEmpty();
    }

    [HumansFact]
    public void BurnerName_ErasedUser_ReturnsSentinel()
    {
        // Mirrors UserRepository.ApplyExpiredDeletionAnonymizationAsync, which writes the
        // sentinel into BurnerName directly.
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.BurnerName = UserInfo.GdprAnonymizedBurnerName;
        user.DisplayName = UserInfo.GdprAnonymizedBurnerName;

        var info = UserInfoFactory.Create(
            user, [], [], profile: null, [], [], []);

        info.BurnerName.Should().Be(UserInfo.GdprAnonymizedBurnerName);
    }

    [HumansFact]
    public void IsActive_MergedTombstone_IsFalse()
    {
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.MergedAt = Instant.FromUtc(2026, 1, 1, 0, 0);
        user.State = UserState.Merged;

        var info = UserInfoFactory.Create(
            user, [], [], NamedProfile(userId), [], [], []);

        info.IsActive.Should().BeFalse();
    }

    [HumansFact]
    public void IsActive_GdprTombstone_IsFalse()
    {
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.State = UserState.Deleted;

        var info = UserInfoFactory.Create(
            user, [], [], NamedProfile(userId), [], [], []);

        info.IsActive.Should().BeFalse();
    }

    [HumansTheory]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.Active)]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void IsTombstone_TombstoneLookingColumns_FollowsStoredState(UserState state)
    {
        // Names, sentinel addresses and merge columns a row may carry never stand in for the state.
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.State = state;
        user.BurnerName = UserInfo.GdprAnonymizedBurnerName;
        user.Email = $"deleted-{userId:N}@deleted.local";
        user.MergedAt = Instant.FromUtc(2026, 1, 1, 0, 0);

        var info = UserInfoFactory.Create(user, [], [], NamedProfile(userId), [], [], []);

        info.IsTombstone.Should().Be(state is UserState.Deleted or UserState.Merged);
    }

    [HumansFact]
    public void Create_ErasedWithBlankBurnerName_ShowsDeletedUser()
    {
        var user = MinimalUser();
        user.BurnerName = string.Empty;
        user.State = UserState.Deleted;

        var info = UserInfoFactory.Create(user, [], [], profile: null, [], [], []);

        info.BurnerName.Should().Be(UserInfo.GdprAnonymizedBurnerName);
    }

    [HumansFact]
    public void IsTombstone_MergedWithoutMergedAt_IsTrue()
    {
        var user = MinimalUser();
        user.State = UserState.Merged;

        var info = UserInfoFactory.Create(user, [], [], profile: null, [], [], []);

        info.IsTombstone.Should().BeTrue();
    }

    [HumansFact]
    public void IsActive_OrdinaryProfiledRow_IsTrue()
    {
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);

        var info = UserInfoFactory.Create(
            user, [], [], NamedProfile(userId), [], [], []);

        info.IsActive.Should().BeTrue();
    }

    [HumansFact]
    public void IsActive_RejectedRow_IsFalse()
    {
        var userId = Guid.NewGuid();
        var user = MinimalUser(userId);
        user.State = UserState.Rejected;

        var info = UserInfoFactory.Create(
            user, [], [], NamedProfile(userId), [], [], []);

        info.IsActive.Should().BeFalse();
    }

    private static Profile NamedProfile(Guid userId) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
        UpdatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
    };
}
