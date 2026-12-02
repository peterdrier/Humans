using System.Security.Claims;
using Humans.Base.Interfaces;
using Humans.Auth.Contracts;
using NodaTime;

namespace Humans.Backdoor.Services;

internal interface IBackdoorApiKeyService : IApplicationService
{
    /// <summary>
    /// The owner or an Admin may create a key. Returns the plaintext: the only moment it exists. Rejects a missing or over-long label and an owner no <see cref="BackdoorScope"/> admits. Owners below Admin and Board get
    /// a key that expires after <see cref="BackdoorApiKeyService.ShortKeyLifetime"/>.
    /// </summary>
    Task<BackdoorKeyCreateResult> CreateAsync(
        Guid ownerUserId, string label, ClaimsPrincipal actor, CancellationToken ct = default);

    /// <summary>Revokes an active key for its owner or an Admin. Null on success; otherwise a missing, forbidden or revoked result.</summary>
    Task<BackdoorKeyError?> RevokeAsync(Guid keyId, ClaimsPrincipal actor, CancellationToken ct = default);

    /// <summary>
    /// Replaces the key with one for the same owner and label, its expiry worked out afresh. Fails as
    /// <see cref="RevokeAsync"/> does, and when its owner no longer qualifies.
    /// </summary>
    Task<BackdoorKeyCreateResult> RotateAsync(
        Guid keyId, ClaimsPrincipal actor, CancellationToken ct = default);

    /// <summary>Visible keys, revoked included, unordered: all for Board/Admin, otherwise the viewer's own. Each row carries its effective expiry and whether
    /// <see cref="IsEligibleAsync"/> admits its owner.</summary>
    Task<IReadOnlyList<BackdoorKeyRow>> ListAsync(ClaimsPrincipal viewer, CancellationToken ct = default);

    /// <summary>Active Admin and Board accounts offered as owners when an Admin creates a key, unordered.</summary>
    Task<IReadOnlyList<Guid>> GetOwnerCandidatesAsync(CancellationToken ct = default);

    /// <summary>
    /// Whether some <see cref="BackdoorScope"/> other than <see cref="BackdoorScope.Member"/> admits this active
    /// account, so it may hold a key.
    /// </summary>
    Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Whether any <see cref="BackdoorScope"/>, members included, admits this active account to the MCP endpoint.</summary>
    Task<bool> MayConnectAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Null when the key is unknown, revoked, expired, or its owner no longer qualifies. Stamps last-used only when it
    /// resolves.
    /// </summary>
    Task<BackdoorKeyOwner?> ResolveOwnerAsync(string presentedKey, CancellationToken ct = default);

    /// <summary>Whether the scope admits this person, read fresh, so a controller or tool declaring it serves them.</summary>
    Task<bool> AdmitsAsync(Guid userId, BackdoorScope scope, CancellationToken ct = default);
}

[method: System.Text.Json.Serialization.JsonConstructor]
internal sealed record BackdoorKeyOwner(Guid UserId, IReadOnlyList<SystemRoleSnapshot> Roles);

internal enum BackdoorKeyError
{
    LabelRequired,
    LabelTooLong,
    NotEligible,
    NotFound,
    AlreadyRevoked,
    NotAllowed,
}

/// <summary><see cref="PlaintextKey"/> is non-null only on success and never retrievable again.</summary>
internal sealed record BackdoorKeyCreateResult(bool Succeeded, string? PlaintextKey, BackdoorKeyError? Error)
{
    public static BackdoorKeyCreateResult Success(string plaintext) => new(true, plaintext, null);

    public static BackdoorKeyCreateResult Failed(BackdoorKeyError error) => new(false, null, error);
}

/// <summary>One row of the key list. Owner display data is stitched by the controller.</summary>
internal sealed record BackdoorKeyRow(
    Guid Id,
    Guid UserId,
    string Label,
    string DisplayPrefix,
    Instant CreatedAt,
    Instant? LastUsedAt,
    Instant? RevokedAt,
    Instant? ExpiresAt,
    bool IsOwnerEligible,
    bool IsExpired,
    bool ViewerMayManage)
{
    public bool IsRevoked => RevokedAt is not null;

    /// <summary>Eligibility and expiry apply even when a key has never been revoked.</summary>
    public bool IsUsable => !IsRevoked && IsOwnerEligible && !IsExpired;

    /// <summary>An expired key may be renewed; a revoked or ineligible one cannot.</summary>
    public bool IsRotatable => ViewerMayManage && !IsRevoked && IsOwnerEligible;
}
