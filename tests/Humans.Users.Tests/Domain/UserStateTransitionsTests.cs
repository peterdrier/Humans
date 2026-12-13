using AwesomeAssertions;
using Humans.Users.Contracts;
using NodaTime;
using Xunit;

namespace Humans.Users.Tests.Domain;

public class UserStateTransitionsTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 6, 1, 12, 0);

    [HumansFact]
    public void PromoteIfNamed_BareWithNames_BecomesActive()
    {
        var user = NamedUser(UserState.Bare);

        UserStateTransitions.PromoteIfNamed(user, ProfileOf(user));

        user.State.Should().Be(UserState.Active);
    }

    [HumansFact]
    public void PromoteIfNamed_BareWithoutProfile_StaysBare()
    {
        var user = NamedUser(UserState.Bare);

        UserStateTransitions.PromoteIfNamed(user, profile: null);

        user.State.Should().Be(UserState.Bare);
    }

    [HumansFact]
    public void PromoteIfNamed_BareWithBlankLastName_StaysBare()
    {
        var user = NamedUser(UserState.Bare);
        user.LastName = " ";

        UserStateTransitions.PromoteIfNamed(user, ProfileOf(user));

        user.State.Should().Be(UserState.Bare);
    }

    [HumansFact]
    public void PromoteIfNamed_ActiveWithBlankNames_StaysActive()
    {
        var user = NamedUser(UserState.Active);
        user.BurnerName = string.Empty;

        UserStateTransitions.PromoteIfNamed(user, ProfileOf(user));

        user.State.Should().Be(UserState.Active);
    }

    [HumansTheory]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void PromoteIfNamed_NotBare_KeepsState(UserState from)
    {
        // A member naming themselves "Deleted User" is a name write, never an erasure.
        var user = NamedUser(from);
        user.BurnerName = UserInfo.GdprAnonymizedBurnerName;

        UserStateTransitions.PromoteIfNamed(user, ProfileOf(user));

        user.State.Should().Be(from);
    }

    [HumansTheory]
    [InlineData(UserState.Active, UserState.DeletePending)]
    [InlineData(UserState.Bare, UserState.DeletePending)]
    [InlineData(UserState.DeletePending, UserState.DeletePending)]
    [InlineData(UserState.Suspended, UserState.Suspended)]
    [InlineData(UserState.AdminSuspended, UserState.AdminSuspended)]
    [InlineData(UserState.Rejected, UserState.Rejected)]
    public void RequestDeletion_LiveAccount_RecordsRequest(UserState from, UserState expected)
    {
        var user = NamedUser(from);
        var hold = Now.Plus(Duration.FromDays(60));

        UserStateTransitions.RequestDeletion(user, Now, Now.Plus(Duration.FromDays(30)), hold).Should().BeTrue();

        user.State.Should().Be(expected);
        user.DeletionRequestedAt.Should().Be(Now);
        user.DeletionScheduledFor.Should().Be(Now.Plus(Duration.FromDays(30)));
        user.DeletionEligibleAfter.Should().Be(hold);
    }

    [HumansTheory]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void RequestDeletion_Tombstone_Refused(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.RequestDeletion(user, Now, Now, eligibleAfter: null).Should().BeFalse();

        user.State.Should().Be(from);
        user.DeletionRequestedAt.Should().BeNull();
    }

    [HumansFact]
    public void CancelDeletion_PendingWithNames_BecomesActive()
    {
        var user = PendingDeletion(NamedUser(UserState.DeletePending));

        UserStateTransitions.CancelDeletion(user, ProfileOf(user)).Should().BeTrue();

        user.State.Should().Be(UserState.Active);
        user.DeletionRequestedAt.Should().BeNull();
        user.DeletionScheduledFor.Should().BeNull();
        user.DeletionEligibleAfter.Should().BeNull();
    }

    [HumansFact]
    public void CancelDeletion_PendingWithoutNames_BecomesBare()
    {
        var user = PendingDeletion(NamedUser(UserState.DeletePending));
        user.FirstName = null;

        UserStateTransitions.CancelDeletion(user, ProfileOf(user)).Should().BeTrue();

        user.State.Should().Be(UserState.Bare);
    }

    [HumansFact]
    public void CancelDeletion_Suspended_StaysSuspended()
    {
        var user = PendingDeletion(NamedUser(UserState.Suspended));

        UserStateTransitions.CancelDeletion(user, ProfileOf(user)).Should().BeTrue();

        user.State.Should().Be(UserState.Suspended);
        user.DeletionRequestedAt.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void CancelDeletion_Tombstone_Refused(UserState from)
    {
        var user = PendingDeletion(NamedUser(from));

        UserStateTransitions.CancelDeletion(user, ProfileOf(user)).Should().BeFalse();

        user.State.Should().Be(from);
        user.DeletionRequestedAt.Should().Be(Now);
    }

    [HumansTheory]
    [InlineData(UserState.Active)]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.DeletePending)]
    public void SuspendForConsent_Live_BecomesSuspended(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.SuspendForConsent(user).Should().BeTrue();

        user.State.Should().Be(UserState.Suspended);
    }

    [HumansTheory]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void SuspendForConsent_WalledState_Refused(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.SuspendForConsent(user).Should().BeFalse();

        user.State.Should().Be(from);
    }

    [HumansTheory]
    [InlineData(UserState.Active)]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Suspended)]
    public void AdminSuspend_LiveOrConsentSuspended_BecomesAdminSuspended(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.AdminSuspend(user).Should().BeTrue();

        user.State.Should().Be(UserState.AdminSuspended);
    }

    [HumansTheory]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void AdminSuspend_Other_Refused(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.AdminSuspend(user).Should().BeFalse();

        user.State.Should().Be(from);
    }

    [HumansTheory]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    public void Unsuspend_WithNames_BecomesActive(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.Unsuspend(user, ProfileOf(user)).Should().BeTrue();

        user.State.Should().Be(UserState.Active);
    }

    [HumansFact]
    public void Unsuspend_WithoutProfile_BecomesBare()
    {
        var user = NamedUser(UserState.Suspended);

        UserStateTransitions.Unsuspend(user, profile: null).Should().BeTrue();

        user.State.Should().Be(UserState.Bare);
    }

    [HumansFact]
    public void Unsuspend_DeletionRequested_BecomesDeletePending()
    {
        var user = PendingDeletion(NamedUser(UserState.AdminSuspended));

        UserStateTransitions.Unsuspend(user, ProfileOf(user)).Should().BeTrue();

        user.State.Should().Be(UserState.DeletePending);
    }

    [HumansTheory]
    [InlineData(UserState.Active)]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void Unsuspend_NotSuspended_Refused(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.Unsuspend(user, ProfileOf(user)).Should().BeFalse();

        user.State.Should().Be(from);
    }

    [HumansTheory]
    [InlineData(UserState.Active)]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    public void Reject_Live_BecomesRejected(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.Reject(user).Should().BeTrue();

        user.State.Should().Be(UserState.Rejected);
    }

    [HumansTheory]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void Reject_RejectedOrTombstone_Refused(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.Reject(user).Should().BeFalse();

        user.State.Should().Be(from);
    }

    [HumansTheory]
    [InlineData(UserState.Active)]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    public void Merge_NotTombstone_BecomesMerged(UserState from)
    {
        var user = PendingDeletion(NamedUser(from));
        var target = Guid.NewGuid();

        UserStateTransitions.Merge(user, target, Now).Should().BeTrue();

        user.State.Should().Be(UserState.Merged);
        user.MergedToUserId.Should().Be(target);
        user.MergedAt.Should().Be(Now);
        user.DeletionRequestedAt.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void Merge_Tombstone_Refused(UserState from)
    {
        var user = NamedUser(from);

        UserStateTransitions.Merge(user, Guid.NewGuid(), Now).Should().BeFalse();

        user.State.Should().Be(from);
        user.MergedToUserId.Should().BeNull();
        user.MergedAt.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(UserState.Active)]
    [InlineData(UserState.Bare)]
    [InlineData(UserState.DeletePending)]
    [InlineData(UserState.Suspended)]
    [InlineData(UserState.AdminSuspended)]
    [InlineData(UserState.Rejected)]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public void Erase_AnyState_BecomesDeleted(UserState from)
    {
        var user = PendingDeletion(NamedUser(from));

        UserStateTransitions.Erase(user);

        user.State.Should().Be(UserState.Deleted);
        user.DeletionRequestedAt.Should().BeNull();
        user.DeletionScheduledFor.Should().BeNull();
        user.DeletionEligibleAfter.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(UserState.Bare, false)]
    [InlineData(UserState.Active, false)]
    [InlineData(UserState.DeletePending, false)]
    [InlineData(UserState.Suspended, true)]
    [InlineData(UserState.AdminSuspended, true)]
    [InlineData(UserState.Rejected, true)]
    [InlineData(UserState.Deleted, true)]
    [InlineData(UserState.Merged, true)]
    public void IsWalled_States_MatchStatusWall(UserState state, bool walled)
    {
        state.IsWalled().Should().Be(walled);
        Enum.GetValues<UserState>().Should().HaveCount(8, "a new state needs its edges here and a walled-or-not decision");
    }

    private static User NamedUser(UserState state) => new()
    {
        Id = Guid.NewGuid(),
        BurnerName = "Burner",
        FirstName = "First",
        LastName = "Last",
        CreatedAt = Now,
        State = state,
    };

    private static User PendingDeletion(User user)
    {
        user.DeletionRequestedAt = Now;
        user.DeletionScheduledFor = Now.Plus(Duration.FromDays(30));
        return user;
    }

    private static Profile ProfileOf(User user) => new()
    {
        Id = Guid.NewGuid(),
        UserId = user.Id,
        CreatedAt = Now,
        UpdatedAt = Now,
    };
}
