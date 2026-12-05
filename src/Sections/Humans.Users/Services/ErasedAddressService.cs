using Humans.Base.Extensions;
using Humans.Audit.Contracts;
using Humans.Users.Data.Repositories;
using Humans.Users.Domain;
using Humans.Users.Helpers;
using NodaTime;

namespace Humans.Users.Services;

/// <summary>
/// The erased list: fingerprints of erased accounts' addresses. Users' address writes and account creation check it,
/// so an import or sign-up never brings an erased person back. Rows are written by the erasure itself.
/// </summary>
internal sealed class ErasedAddressService(IUserRepository repo, IAuditLogService audit)
{
    internal const string AuditSubjectType = "ErasedAddress";

    public async Task<bool> IsErasedAsync(string email, CancellationToken ct = default) =>
        await GetErasedOnAsync(email, ct) is not null;

    /// <summary>The day the address was erased, or null when it isn't on the list.</summary>
    public Task<LocalDate?> GetErasedOnAsync(string email, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(email)
            ? Task.FromResult<LocalDate?>(null)
            : repo.GetErasedOnAsync(ErasedAddressFingerprint.Compute(email), ct);

    public Task<IReadOnlyList<ErasedAddress>> GetAllAsync(CancellationToken ct = default) =>
        repo.GetErasedAddressesAsync(ct);

    /// <summary>For a person the Board agreed may come back. False when the address wasn't on the list.</summary>
    public async Task<bool> RemoveAsync(string email, Guid actorId, CancellationToken ct = default)
    {
        var fingerprint = ErasedAddressFingerprint.Compute(email);
        var erasedOn = await repo.GetErasedOnAsync(fingerprint, ct);
        if (erasedOn is null || !await repo.RemoveErasedAddressAsync(fingerprint, ct))
            return false;

        await audit.LogAsync(UsersAuditActions.ErasedAddressRemoved, AuditSubjectType, new Guid(fingerprint.AsSpan(0, 16)),
            $"Removed erased address {ShortFingerprint(fingerprint)} (erased on {erasedOn.Value.ToInvariantDate()}) from the list",
            actorId);
        return true;
    }

    /// <summary>Enough to tell rows apart on the admin page, and to match an audit entry to a row.</summary>
    public static string ShortFingerprint(byte[] fingerprint) => Convert.ToHexString(fingerprint, 0, 4).ToLowerInvariant();
}
