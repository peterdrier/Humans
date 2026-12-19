namespace Humans.Users.Contracts;

/// <summary>The file extension a profile picture's storage key carries for its content type.</summary>
public static class ProfilePictureStorageKeys
{
    public static string ExtensionFromContentType(string contentType) => contentType switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        _ => string.Empty,
    };
}
