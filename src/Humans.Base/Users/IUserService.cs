namespace Humans.Users.Contracts;

/// <summary>
/// Every <see cref="UserInfo"/> accessor resolves a merged-away id forward to the surviving account, so no caller
/// follows a chain. <see cref="UserInfo.MergedUserIds"/> is the one place archived ids surface, for callers that
/// union rows by them.
/// </summary>
public interface IUserService
{
    /// <summary>
    /// A merged-away id returns the survivor's record. Null when no row exists or the row is erased
    /// (<see cref="UserInfo.IsTombstone"/>); only <see cref="GetRawUserInfoAsync"/> returns an erased row. A controller
    /// needing only the signed-in user's id reads <c>GetCurrentUserId()</c> instead of calling this.
    /// </summary>
    ValueTask<UserInfo?> GetUserInfoAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// One entry per living human: merge tombstones and erased rows are omitted. A new collection per call, so
    /// callers can iterate without locking.
    /// </summary>
    Task<IReadOnlyCollection<UserInfo>> GetAllUserInfosAsync(CancellationToken ct = default);

    /// <summary>
    /// Keyed by the requested id, valued by the resolved record: all three ids of an A→B→C chain map to C. Ids with
    /// no user are absent. An erased id keeps its own <see cref="UserState.Deleted"/> row, so name displays still read
    /// "Deleted User"; callers that act on people check <see cref="UserInfo.IsTombstone"/>. Duplicates in
    /// <paramref name="userIds"/> are fine; callers need not de-duplicate.
    /// </summary>
    ValueTask<IReadOnlyDictionary<Guid, UserInfo>> GetUserInfosAsync(
        IEnumerable<Guid> userIds,
        CancellationToken ct = default);

    /// <summary>
    /// The safety cap selects the highest-scoring matches; callers own presentation ordering. Rejected and
    /// profileless users are never matched, nor emergency contacts. Services are auth-free, so passing <see cref="PersonSearchFields.Admin"/>
    /// or <see cref="PersonSearchFields.LegalName"/> from a non-admin endpoint is a bug only review catches.
    /// </summary>
    Task<IReadOnlyList<HumanSearchResult>> SearchUsersAsync(
        string query,
        PersonSearchFields fields,
        int limit = 10,
        CancellationToken ct = default);

    /// <summary>
    /// No merge redirect: a tombstone comes back as itself. Only for Users' merge, deletion and admin code, Auth's
    /// token-bound identity checks, the claims transformation, which must stamp a tombstone's
    /// <see cref="UserState.Merged"/>, the shared person display (an erased author still reads "Deleted User"), and
    /// Teams' refusal that names why an account can't join. Null when no row exists.
    /// </summary>
    ValueTask<UserInfo?> GetRawUserInfoAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Tombstones included. Cheap to filter by id: it is the warmed snapshot.</summary>
    Task<IReadOnlyCollection<UserInfo>> GetAllRawUserInfosAsync(CancellationToken ct = default);

    /// <summary>Verified addresses only, with the gmail/googlemail twin. Null if no match.</summary>
    Task<UserInfo?> GetByEmailOrAlternateAsync(string email, CancellationToken ct = default);
}
