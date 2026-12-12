namespace Humans.Users.Contracts;

/// <summary>
/// Resolved reads follow merges to the survivor. Raw reads preserve the requested account.
/// Use <see cref="UserInfo.MergedUserIds"/> to include rows owned by earlier identities.
/// </summary>
public interface IUserService
{
    /// <summary>
    /// Returns null for a missing or erased account. The batch lookup keeps erased rows for display.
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
