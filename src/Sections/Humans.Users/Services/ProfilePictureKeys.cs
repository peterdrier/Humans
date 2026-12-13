using Humans.Users.Contracts;

namespace Humans.Users.Services;

/// <summary>
/// Each upload gets a fresh versioned key named by the user id, so a replacement never overwrites the
/// previous bytes before metadata commits. A null stored key resolves the legacy deterministic key,
/// named by the profile id until <c>users.profile-pictures-by-user-id</c> has run everywhere.
/// </summary>
internal static class ProfilePictureKeys
{
    public const string Prefix = "uploads/profile-pictures/";

    public static string NewVersioned(Guid userId, string contentType) =>
        $"{Prefix}{userId}-{Guid.NewGuid():N}{ProfilePictureStorageKeys.ExtensionFromContentType(contentType)}";

    public static string? Resolve(Guid profileId, string? contentType, string? storedKey) =>
        contentType is null
            ? null
            : storedKey ?? ProfilePictureStorageKeys.ProfilePictureKey(profileId, contentType);

    /// <summary>The id a key's file name starts with: a user id, or a profile id on a legacy key.</summary>
    public static Guid? NamedId(string key) =>
        key.StartsWith(Prefix, StringComparison.Ordinal)
        && key.Length >= Prefix.Length + 36
        && Guid.TryParseExact(key.AsSpan(Prefix.Length, 36), "D", out var id)
            ? id
            : null;
}
