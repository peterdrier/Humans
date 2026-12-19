using Humans.Users.Contracts;

namespace Humans.Users.Services;

/// <summary>
/// Each upload gets a fresh versioned key named by the user id, so a replacement never overwrites the
/// previous bytes before metadata commits.
/// </summary>
internal static class ProfilePictureKeys
{
    // PrivateUploadMiddleware 404s this subpath, so reads go through the picture service and its GDPR gate.
    public const string Prefix = "uploads/profile-pictures/";

    public static string NewVersioned(Guid userId, string contentType) =>
        $"{Prefix}{userId}-{Guid.NewGuid():N}{ProfilePictureStorageKeys.ExtensionFromContentType(contentType)}";

    /// <summary>The stored key, or null when the profile has no picture.</summary>
    public static string? Resolve(string? contentType, string? storedKey) =>
        contentType is null ? null : storedKey;
}
