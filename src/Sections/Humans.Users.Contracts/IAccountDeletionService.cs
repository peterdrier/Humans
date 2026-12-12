using Humans.Base.Attributes;
using Humans.Onboarding.Contracts;
using NodaTime;

namespace Humans.Users.Contracts;

/// <summary>
/// Owns the cross-section write order of public deletion actions; foundational services only delete their own
/// data, and this calls them, so the call graph flows one way.
/// </summary>
public interface IAccountDeletionService
{
    /// <summary>
    /// Schedules deletion after <see cref="Humans.Gdpr.Contracts.DeletionGracePeriod"/> (held past the event for a ticket holder) and revokes team memberships and
    /// role assignments at once, so access goes without waiting out the grace period. The pending marker and
    /// revocations commit together; the audit and confirmation email follow the commit.
    /// <c>NotFound</c>, or <c>AlreadyPending</c> when a request is open. For the person, or an Admin acting on
    /// their behalf (asked by email).
    /// </summary>
    Task<DeletionRequestResult> RequestDeletionAsync(Guid userId, CancellationToken ct = default);

    /// <summary><c>NotFound</c>, or <c>NoDeletionPending</c> when no request is open.</summary>
    Task<OnboardingResult> CancelDeletionAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// An Admin's immediate anonymization outside the grace period, with caches invalidated and an
    /// <c>AccountPurged</c> audit entry. <c>NotFound</c> if the user doesn't exist.
    /// </summary>
    Task<OnboardingResult> PurgeAsync(Guid userId, CancellationToken ct = default);

    /// <summary>As <see cref="PurgeAsync(Guid, CancellationToken)"/>, for an actor the caller has checked.</summary>
    [InternalContract]
    Task<OnboardingResult> PurgeAsync(Guid userId, Guid actorId, CancellationToken ct = default);
}

/// <summary>
/// On success, <see cref="EffectiveDeletionDate"/> is the later of the scheduled date and any ticket-holder floor,
/// and <see cref="IsHeldForTicket"/> says which copy to render. <c>ErrorKey</c>: <c>NotFound</c>, <c>AlreadyPending</c>.
/// </summary>
public sealed record DeletionRequestResult(
    bool Success,
    string? ErrorKey = null,
    Instant? EffectiveDeletionDate = null,
    bool IsHeldForTicket = false);
