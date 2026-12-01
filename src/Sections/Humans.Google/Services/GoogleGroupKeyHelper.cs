namespace Humans.Google.Services;

internal static class GoogleGroupKeyHelper
{
    public static string? TryGetGroupKey(
        string googleId,
        string? url,
        string? teamGoogleGroupEmail = null,
        string? configuredDomain = null)
    {
        if (!string.IsNullOrWhiteSpace(teamGoogleGroupEmail))
            return teamGoogleGroupEmail.Trim();

        var urlEmail = TryDeriveGroupEmail(url, configuredDomain);
        if (!string.IsNullOrWhiteSpace(urlEmail))
            return urlEmail;

        return googleId.Contains('@', StringComparison.Ordinal)
            ? googleId.Trim()
            : null;
    }

    private static string? TryDeriveGroupEmail(string? url, string? configuredDomain = null)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        const string marker = "/g/";
        var idx = url.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
            return null;

        var prefix = url[(idx + marker.Length)..].TrimEnd('/');
        var beforeGroup = url[..idx];
        const string domainMarker = "/a/";
        var domainIdx = beforeGroup.LastIndexOf(domainMarker, StringComparison.Ordinal);
        var domain = domainIdx < 0
            ? configuredDomain?.Trim()
            : beforeGroup[(domainIdx + domainMarker.Length)..];
        return string.IsNullOrWhiteSpace(prefix) || string.IsNullOrWhiteSpace(domain)
            ? null
            : $"{prefix}@{domain}";
    }
}
