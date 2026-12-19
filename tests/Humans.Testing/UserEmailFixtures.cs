using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Testing;

public static class UserEmailFixtures
{
    public static UserEmailRowSnapshot Row(
        Guid userId,
        string email,
        bool verified = true,
        Guid? id = null,
        bool isPrimary = false) =>
        new(
            id ?? Guid.NewGuid(),
            userId,
            email,
            verified,
            Provider: null,
            ProviderKey: null,
            isPrimary,
            Visibility: null,
            VerificationSentAt: null,
            CreatedAt: Instant.FromUtc(2026, 1, 1, 0, 0),
            UpdatedAt: Instant.FromUtc(2026, 1, 1, 0, 0));

    /// <summary>A verified primary row: where <c>User.Email</c> and <c>UserInfo.Email</c> read an address from.</summary>
    internal static UserEmail Primary(Guid userId, string email) =>
        new() { Id = Guid.NewGuid(), UserId = userId, Email = email, IsVerified = true, IsPrimary = true };

    /// <summary><paramref name="info"/> with <paramref name="email"/> as its only address, verified and primary; none when null.</summary>
    public static UserInfo WithEmail(this UserInfo info, string? email) =>
        info with
        {
            UserEmails = email is null
                ? []
                : [new UserEmailInfo(Guid.NewGuid(), email, true, true, null, null, null, null, default, default)],
        };
}
