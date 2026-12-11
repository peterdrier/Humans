using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Users.Domain;

/// <summary>
/// The only writer of <see cref="User.State"/>. Each method is one named edge: a move the machine has no edge for
/// returns false and leaves the row untouched; otherwise it writes the state with its evidence columns, in the
/// caller's save. Nothing reads a state back off the columns.
/// </summary>
internal static class UserStateTransitions
{
    /// <summary>Bare → Active once the required names are filled. A name write moves no other state.</summary>
    public static void PromoteIfNamed(User user, Profile? profile)
    {
        if (user.State == UserState.Bare && HasRequiredNames(user, profile))
            user.State = UserState.Active;
    }

    /// <summary>
    /// Active or Bare → DeletePending. A walled account's request lands on the deletion columns only, and a pending
    /// one only moves its dates. Refused once erased or merged.
    /// </summary>
    public static bool RequestDeletion(User user, Instant requestedAt, Instant scheduledFor, Instant? eligibleAfter)
    {
        if (IsTombstone(user))
            return false;

        user.DeletionRequestedAt = requestedAt;
        user.DeletionScheduledFor = scheduledFor;
        user.DeletionEligibleAfter = eligibleAfter;
        if (user.State is UserState.Active or UserState.Bare)
            user.State = UserState.DeletePending;
        return true;
    }

    /// <summary>
    /// DeletePending → Active, or Bare while names are missing. Any other state keeps it. Refused once erased or merged.
    /// </summary>
    public static bool CancelDeletion(User user, Profile? profile)
    {
        if (IsTombstone(user))
            return false;

        ClearDeletionRequest(user);
        if (user.State == UserState.DeletePending)
            user.State = Released(user, profile);
        return true;
    }

    /// <summary>Active, Bare or DeletePending → Suspended, for missing consents.</summary>
    public static bool SuspendForConsent(User user)
    {
        if (user.State is not (UserState.Active or UserState.Bare or UserState.DeletePending))
            return false;

        user.State = UserState.Suspended;
        return true;
    }

    /// <summary>Active, Bare, DeletePending or Suspended → AdminSuspended.</summary>
    public static bool AdminSuspend(User user)
    {
        if (user.State is not (UserState.Active or UserState.Bare or UserState.DeletePending or UserState.Suspended))
            return false;

        user.State = UserState.AdminSuspended;
        return true;
    }

    /// <summary>
    /// Suspended or AdminSuspended → DeletePending when deletion was requested, else Active, or Bare while names are
    /// missing.
    /// </summary>
    public static bool Unsuspend(User user, Profile? profile)
    {
        if (user.State is not (UserState.Suspended or UserState.AdminSuspended))
            return false;

        user.State = Released(user, profile);
        return true;
    }

    /// <summary>Active, Bare, DeletePending, Suspended or AdminSuspended → Rejected. Consent keeps the record.</summary>
    public static bool Reject(User user)
    {
        if (user.State == UserState.Rejected || IsTombstone(user))
            return false;

        user.State = UserState.Rejected;
        return true;
    }

    /// <summary>Any state but Deleted or Merged → Merged, with the merge columns. A pending deletion is dropped.</summary>
    public static bool Merge(User user, Guid targetUserId, Instant at)
    {
        if (IsTombstone(user))
            return false;

        ClearDeletionRequest(user);
        user.MergedToUserId = targetUserId;
        user.MergedAt = at;
        user.State = UserState.Merged;
        return true;
    }

    /// <summary>
    /// Any state → Deleted: Article 17 outranks every other state, and a re-run of an interrupted erasure lands here
    /// again. The deletion request is spent.
    /// </summary>
    public static void Erase(User user)
    {
        ClearDeletionRequest(user);
        user.State = UserState.Deleted;
    }

    /// <summary>Erased or merged: terminal, so the account takes no new personal data or credentials.</summary>
    public static bool IsTombstone(User user) => user.State is UserState.Deleted or UserState.Merged;

    /// <summary>Where a human leaves a temporary state for: a pending deletion, else the name gate.</summary>
    private static UserState Released(User user, Profile? profile) =>
        user.DeletionRequestedAt is not null ? UserState.DeletePending
        : HasRequiredNames(user, profile) ? UserState.Active
        : UserState.Bare;

    private static bool HasRequiredNames(User user, Profile? profile) =>
        profile is not null
        && !string.IsNullOrWhiteSpace(user.BurnerName)
        && !string.IsNullOrWhiteSpace(user.FirstName)
        && !string.IsNullOrWhiteSpace(user.LastName);

    private static void ClearDeletionRequest(User user)
    {
        user.DeletionRequestedAt = null;
        user.DeletionScheduledFor = null;
        user.DeletionEligibleAfter = null;
    }
}
