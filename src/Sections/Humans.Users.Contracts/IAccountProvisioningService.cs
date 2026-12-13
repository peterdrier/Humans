using NodaTime;

namespace Humans.Users.Contracts;

/// <summary>Idempotent account creation for the import jobs.</summary>
public interface IAccountProvisioningService
{
    /// <summary>
    /// Matches on <c>User.Email</c> and every <c>UserEmail</c> row. A blank <paramref name="displayName"/> falls
    /// back to the email prefix. An unmatched address of an erased account creates nothing (null user id).
    /// </summary>
    Task<AccountProvisioningResult> FindOrCreateUserByEmailAsync(
        string email, string? displayName, ContactSource source,
        CancellationToken ct = default);

    /// <summary>
    /// Replaces the planned unverified, unlinked email row and provisions its contact account atomically. Refuses
    /// stale plans; a metadata or commit failure keeps the original row. Best-effort success audits follow the commit.
    /// An erased address keeps the original row and creates nothing (null user id).
    /// </summary>
    Task<AccountProvisioningResult> ReplaceUnverifiedEmailAsync(
        Guid userId, Guid emailId, string email, string? displayName, ContactSource source,
        CancellationToken ct = default);

    /// <summary>
    /// After Auth has verified the token. A double submit signs in the existing owner; otherwise creates the user,
    /// its verified email and a stub profile, rolling back the user if the email row fails. A new account starts in
    /// <paramref name="language"/> when it is supported; an existing account keeps its own.
    /// </summary>
    Task<SignInLinkSignupResult> CompleteSignInLinkSignupAsync(
        string email,
        string burnerName,
        string firstName,
        string lastName,
        string language,
        CancellationToken ct = default);

    /// <summary>
    /// A bare account with no email, profile or password, for fixed system accounts and dev seed data. Returns
    /// Identity's error descriptions, empty on success. <paramref name="lastSignInAt"/> is seed fixture data only:
    /// a real sign-in records the login through <see cref="IUserWrite.RecordSignInAsync"/>.
    /// </summary>
    Task<IReadOnlyList<string>> CreateAccountAsync(
        Guid userId, string burnerName, Instant createdAt, Instant? lastSignInAt = null);
}

/// <summary><paramref name="UserId"/> is null when the address belongs to an erased account and nothing was created.</summary>
public record AccountProvisioningResult(Guid? UserId, bool Created);

/// <summary><paramref name="UserId"/> is null unless <paramref name="Outcome"/> is <see cref="SignInLinkSignupOutcome.Created"/> or <see cref="SignInLinkSignupOutcome.ExistingUser"/>.</summary>
public sealed record SignInLinkSignupResult(
    SignInLinkSignupOutcome Outcome,
    Guid? UserId);

public enum SignInLinkSignupOutcome
{
    Created,
    ExistingUser,
    Failed,

    /// <summary>The address belongs to an erased account; nothing was created.</summary>
    ErasedAddress,
}
