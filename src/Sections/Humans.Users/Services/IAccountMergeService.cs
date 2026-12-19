using Humans.Base.Attributes;
using Humans.Base.Interfaces;

namespace Humans.Users.Services;

internal interface IAccountMergeService : IApplicationService
{
    /// <summary>
    /// The one merge primitive: runs the <c>IUserMerge</c> fan-out, settles the optional pending email (non-fatal),
    /// then tombstones the archived account last, which is the commit point. No wrapping transaction, so it is
    /// safely retryable: a fault part-way is audited as <c>AccountMergeFailed</c> and merging the same pair
    /// again finishes it. Returns a refusal if the ids are equal, either user is missing, or either is already
    /// tombstoned (merged or deleted). <paramref name="actorUserId"/> is the admin, or the account holder
    /// merging their own two accounts, whom the caller has checked.
    /// </summary>
    [InternalContract]
    Task<AccountMergeResult> MergeAsync(
        Guid survivorUserId, Guid archivedUserId, Guid actorUserId,
        string? notes = null, Guid? pendingEmailIdToVerify = null,
        CancellationToken ct = default);

    /// <summary>An Admin merges two accounts: <see cref="MergeAsync"/>, with the Admin as actor.</summary>
    Task<AccountMergeResult> AdminMergeAsync(
        Guid survivorUserId, Guid archivedUserId, string? notes = null, CancellationToken ct = default);
}

internal sealed record AccountMergeResult(string? Refusal = null);
