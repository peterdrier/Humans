using Humans.Base.Helpers;
using Humans.Google.Contracts;
using Humans.Users.Contracts;

namespace Humans.Google.Services;

/// <summary>Shared eligibility and Google identity policy for membership fan-outs.</summary>
internal static class GoogleSyncMemberHydration
{
    public static async Task<Dictionary<Guid, GoogleSyncMember>> LoadAsync(
        IReadOnlyCollection<Guid> userIds,
        IUserService userService,
        IGoogleService identityService,
        CancellationToken ct)
    {
        if (userIds.Count == 0)
            return [];

        var users = await userService.GetUserInfosAsync(userIds, ct);
        var identities = await identityService.GetWorkspaceIdentitiesAsync(userIds, ct);

        var result = new Dictionary<Guid, GoogleSyncMember>();
        foreach (var userId in userIds)
        {
            if (!users.TryGetValue(userId, out var user))
                continue;
            // A merged-away claim must not be reinterpreted as a survivor's membership.
            if (user.Id != userId)
                continue;
            if (!identities.TryGetValue(userId, out var identity))
                continue;
            if (!CanReceiveAccess(user))
                continue;

            // Both Google APIs reject Gmail "+tag" grants and report the canonical form; other domains keep their
            // exact address. The stored identity address is kept so a verdict lands on the address attempted.
            result[user.Id] = new GoogleSyncMember(
                user.Id, EmailNormalization.CanonicalizeGmail(identity.Email), user.BurnerName, user.ProfilePictureUrl,
                identity.Email, DriveRefused: identity.Status == GoogleEmailStatus.Rejected);
        }

        return result;
    }

    internal static bool CanReceiveAccess(UserInfo user) => AccessBlocker(user) is null;

    /// <summary>The first reason the member may not hold Google access, or null when they may. A Drive refusal
    /// is not one: it only stops Drive adds, and never touches Groups or access already held.</summary>
    internal static string? AccessBlocker(UserInfo user) =>
        user.State == UserState.Rejected ? "their signup was rejected"
        : user.IsSuspended ? "they are suspended"
        : user.IsDeletionPending ? "their account deletion is pending"
        : null;
}

/// <summary>One member a Google fan-out grants access to. <c>Email</c> is the Gmail-canonical form
/// Google is called with; <c>IdentityEmail</c> is the member's Workspace identity address as
/// stored, which <see cref="IWorkspaceIdentityManagement.SetStatusFromSyncAsync"/> matches a
/// verdict against. <c>DriveRefused</c>: Drive refused this address before, so Drive does not try to add it again.</summary>
internal sealed record GoogleSyncMember(
    Guid UserId, string Email, string DisplayName, string? ProfilePictureUrl, string IdentityEmail, bool DriveRefused);
