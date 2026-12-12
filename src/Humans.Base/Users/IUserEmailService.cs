using NodaTime;
using Humans.Base.Attributes;

namespace Humans.Users.Contracts;

public interface IUserEmailService
{
    /// <summary>In display order.</summary>
    Task<IReadOnlyList<UserEmailEditDto>> GetUserEmailsAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>Whether the verification resend cooldown has elapsed for a pending row.</summary>
    Task<(bool CanAdd, int MinutesUntilResend, Guid? PendingEmailId)>
        GetEmailCooldownInfoAsync(Guid pendingEmailId, CancellationToken ct = default);

    /// <summary>Filtered by the viewer's access level.</summary>
    Task<IReadOnlyList<UserEmailDto>> GetVisibleEmailsAsync(
        Guid userId,
        ContactFieldVisibility accessLevel,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a pending address, audits it and queues its confirmation email. Returns the link's token, or an
    /// ErrorKey. The result is the same whether or not another account has the address, so a caller cannot
    /// learn who is a member; only the mail to the address says so. A refusal creates no row, token, audit or
    /// email. After insertion, audit and queueing finish independently of request cancellation; dependency
    /// failures propagate. For the person or a Users Admin.
    /// </summary>
    [ExternalWrite]
    Task<AddEmailResult> AddEmailAsync(
        Guid userId,
        string email,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// An Admin verifies a pending plain row without a link, having confirmed ownership another way. Refuses with
    /// an ErrorKey when another account has the address confirmed: those two accounts are merged instead. Returns
    /// <see cref="VerifyEmailResult.NoPendingVerification"/> when the row is missing, already verified or
    /// provider-attached (those verify through the OAuth callback). Dependency faults propagate.
    /// </summary>
    Task<VerifyEmailResult> AdminMarkVerifiedAsync(
        Guid userId,
        Guid emailId,
        CancellationToken cancellationToken = default);

    /// <summary>As <see cref="AdminMarkVerifiedAsync"/>, for an actor the caller has already checked.</summary>
    [InternalContract]
    Task<VerifyEmailResult> MarkVerifiedAsync(
        Guid userId,
        Guid emailId,
        Guid actorUserId,
        CancellationToken cancellationToken = default);

    /// <summary>Sets the notification target. Refuses a missing or unverified row. For the person or a Users Admin.</summary>
    Task<UpdateEmailResult> SetPrimaryAsync(
        Guid userId,
        Guid emailId,
        CancellationToken cancellationToken = default);

    /// <summary>Refuses a missing row. For the person or a Users Admin.</summary>
    Task<UpdateEmailResult> SetVisibilityAsync(
        Guid userId,
        Guid emailId,
        ContactFieldVisibility? visibility,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Provider-attached rows must go through <see cref="UnlinkAsync"/>. Also refuses the primary row, the last
    /// verified row, and a row whose address is linked to the user's event ticket (a vendor re-sync could
    /// disconnect the ticket). For the person or a Users Admin.
    /// </summary>
    Task<DeleteEmailResult> DeleteEmailAsync(
        Guid userId,
        Guid emailId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="DeleteEmailAsync"/> with no row audit, for transactional provisioning, which audits after its
    /// commit.
    /// </summary>
    [InternalContract]
    Task<DeleteEmailResult> DeletePlainEmailAsync(
        Guid userId,
        Guid emailId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// No verification flow. A @nobodies.team address becomes the notification target. An existing address returns
    /// Added=false without an error; expected refusals return ErrorKey without adding an address. No row audit:
    /// provisioning and seeding callers audit their own workflow.
    /// </summary>
    [InternalContract]
    Task<UserEmailAddResult> AddVerifiedEmailAsync(
        Guid userId,
        string email,
        CancellationToken cancellationToken = default);

    /// <summary>An Admin's recovery: as <see cref="AddVerifiedEmailAsync"/>, audited to the Admin.</summary>
    Task<UserEmailAddResult> AdminAddVerifiedEmailAsync(
        Guid userId,
        string email,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// For freshly provisioned accounts, so the row goes through the same primary invariant and cache invalidation
    /// as every other add. Skips an address the user already has.
    /// </summary>
    Task AddProvisionedEmailAsync(
        Guid userId,
        string email,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Every row across all users matching <paramref name="email"/>; <paramref name="aliased"/> adds the
    /// gmail/googlemail twin. A caller that mutates state must treat more than one distinct owner as ambiguous:
    /// verified-address uniqueness can drift. Served from the <c>UserInfo</c> cache.
    /// </summary>
    Task<IReadOnlyList<UserEmailRowSnapshot>> FindByAddressAsync(
        string email,
        bool aliased,
        bool verifiedOnly,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The verified primary row, else <c>User.Email</c>; users with neither are absent. Keyed by the requested id,
    /// with the resolved human's address: a merged-away id gets the survivor's.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> GetNotificationTargetEmailsAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken = default);

    /// <summary>Empty when the user has no emails.</summary>
    Task<IReadOnlyList<UserEmailRowSnapshot>> GetEntitiesByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>Users with no notification target are absent.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetNotificationEmailsByUserIdsAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken = default);

    /// <summary>Case-insensitive.</summary>
    Task<IReadOnlyList<UserEmailMatch>> MatchByEmailsAsync(
        IReadOnlyCollection<string> emails,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Recovery: clears the flag without promoting a sibling, leaving the user without a primary until
    /// <see cref="SetPrimaryAsync"/> or the next mutating path. A refusal carries one key: not found, not primary,
    /// or the only verified primary. For the person or a Users Admin.
    /// </summary>
    Task<UpdateEmailResult> ClearPrimaryAsync(
        Guid userId, Guid userEmailId,
        CancellationToken cancellationToken = default);

    /// <summary>Users whose verified rows don't have exactly one primary.</summary>
    Task<IReadOnlyList<UserEmailFlagViolation>> GetEmailFlagViolationsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Rows whose user is missing or a merge tombstone.</summary>
    Task<IReadOnlyList<UserEmailOrphan>> GetOrphanUserEmailsAsync(CancellationToken ct = default);

    /// <summary>An Admin deletes an orphan row. False if the row no longer exists.</summary>
    Task<bool> DeleteByIdAsync(Guid emailId, CancellationToken ct = default);

    /// <summary>
    /// Removes a provider login and its matching email row, if present. Pass a null email id and the
    /// provider/key to resolve a login, including one without an email row. Refuses when it would leave
    /// <paramref name="userId"/> (the target, not the caller) with no verified email: magic link needs one too, so
    /// that would be a full lockout. For the person or a Users Admin.
    /// </summary>
    Task<UnlinkEmailResult> UnlinkAsync(
        Guid userId,
        Guid? userEmailId,
        CancellationToken cancellationToken = default,
        string? provider = null,
        string? providerKey = null);

    /// <summary>
    /// The one OAuth-callback path that mutates email rows, after the login row points at <paramref name="userId"/>.
    /// In one transaction:
    /// <list type="number">
    /// <item>Tagged row at <paramref name="claimEmail"/> → <see cref="ReconcileOutcome.NoChange"/>.</item>
    /// <item>Another row of this user holds the claim email → tag-move (union <c>IsPrimary</c>, force verify, delete
    /// the old row) → <see cref="ReconcileOutcome.TagMoved"/>.</item>
    /// <item>Tagged row elsewhere, no row holds the claim email → rewrite → <see cref="ReconcileOutcome.EmailRewritten"/>.</item>
    /// <item>No tagged row and no row holds it → insert a verified tagged row → <see cref="ReconcileOutcome.NewRowCreated"/>.</item>
    /// </list>
    /// If another account already has the claim email confirmed, nothing changes
    /// (<see cref="ReconcileOutcome.CrossUserBlocked"/>): a sign-in never moves an address between accounts,
    /// whatever the provider asserts. Nor does anything change when the claim email belongs to an erased account
    /// (<see cref="ReconcileOutcome.NoChange"/>). This writes every audit row itself, so callers must not.
    /// Sign-in must never block on it: the caller swallows its exceptions.
    /// </summary>
    Task<OAuthReconcileResult> ReconcileOAuthIdentityAsync(
        Guid userId,
        string provider,
        string providerKey,
        string claimEmail,
        bool claimEmailVerified,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The verified-email unique index caught a concurrent cross-user collision past the pre-check. A domain type so
/// Web never imports Npgsql.
/// </summary>
public sealed class OAuthReconcileConcurrencyException : Exception
{
    public OAuthReconcileConcurrencyException() { }
    public OAuthReconcileConcurrencyException(string message) : base(message) { }
    public OAuthReconcileConcurrencyException(string message, Exception inner)
        : base(message, inner) { }
}

public enum ReconcileOutcome
{
    NoChange,
    EmailRewritten,
    /// <summary>Flags unioned, old row deleted.</summary>
    TagMoved,
    NewRowCreated,
    /// <summary>Another account has the claim email confirmed. Nothing changed.</summary>
    CrossUserBlocked,
}

/// <summary>Informational: the service writes the audit rows itself.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="PreviousEmail">The tagged row's old address, for EmailRewritten or TagMoved; null otherwise.</param>
/// <param name="AffectedRowId">The signing user's row now carrying the tag; null for CrossUserBlocked.</param>
/// <param name="BlockingUserId">The other account, for CrossUserBlocked.</param>
/// <param name="BlockingRowId">Its confirmed row.</param>
/// <param name="BlockingEmail">The address on that row.</param>
public record OAuthReconcileResult(
    ReconcileOutcome Outcome,
    string? PreviousEmail,
    Guid? AffectedRowId,
    Guid? BlockingUserId,
    Guid? BlockingRowId,
    string? BlockingEmail);

public record UserEmailMatch(
    string Email,
    Guid UserId,
    bool IsPrimary,
    bool IsVerified,
    Instant UpdatedAt);

/// <summary>For the admin remediation screen.</summary>
/// <param name="UserId">The user.</param>
/// <param name="VerifiedCount">Verified rows.</param>
/// <param name="VerifiedPrimaryCount">Verified primary rows; healthy is 1, or 0 with no verified rows.</param>
/// <param name="HasPrimaryProblem">Verified rows exist and <see cref="VerifiedPrimaryCount"/> isn't 1.</param>
public record UserEmailFlagViolation(
    Guid UserId,
    int VerifiedCount,
    int VerifiedPrimaryCount,
    bool HasPrimaryProblem);

public record UserEmailOrphan(
    Guid UserId,
    Guid EmailId,
    string Email);

public sealed record UserEmailRowSnapshot(
    Guid Id,
    Guid UserId,
    string Email,
    bool IsVerified,
    string? Provider,
    string? ProviderKey,
    bool IsPrimary,
    ContactFieldVisibility? Visibility,
    Instant? VerificationSentAt,
    Instant CreatedAt,
    Instant UpdatedAt);
