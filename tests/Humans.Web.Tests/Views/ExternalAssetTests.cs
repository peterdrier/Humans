using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Humans.Web.Tests.Views;

/// <summary>
/// Stylesheets, scripts and fonts are served from <c>wwwroot</c> (pinned copies under <c>Humans.Web/wwwroot/lib</c>),
/// never from another host. Live data services (map tiles, Google Maps) are not libraries and stay external.
/// </summary>
public partial class ExternalAssetTests
{
    // A script/link tag or CSS import pointing off-site, a library CDN host, or an off-site asset file in a string.
    [GeneratedRegex("""
        <(?:script|link)\b[^>]*?\s(?:src|href)\s*=\s*["'](?:https?:)?//
        | @import\s+(?:url\()?\s*["']?(?:https?:)?//
        | url\(\s*["']?(?:https?:)?//
        | //(?:[\w-]+\.)*(?:jsdelivr\.net|unpkg\.com|cdnjs\.cloudflare\.com|bootstrapcdn\.com|code\.jquery\.com|esm\.sh|fonts\.googleapis\.com|fonts\.gstatic\.com)\b
        | (?<!href=)["'`](?:https?:)?//[^"'`\s]+\.(?:m?js|css|woff2?|ttf)(?:\?[^"'`\s]*)?["'`]
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ExternalAsset();

    [HumansFact]
    public void Sources_AssetUrl_IsSameOrigin()
    {
        var offenders = ListSourceFiles()
            .SelectMany(f => ExternalAsset().Matches(File.ReadAllText(f)).Select(m => $"{f}: {m.Value}"))
            .ToList();

        offenders.Should().BeEmpty("assets are vendored under Humans.Web/wwwroot/lib");
    }

    // Vendored scripts mention URLs in comments and unused defaults; the CSP stops those. Their stylesheets are checked.
    private static IEnumerable<string> ListSourceFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Humans.slnx")))
            dir = dir.Parent;
        var src = Path.Combine(dir?.FullName ?? AppContext.BaseDirectory, "src");

        return Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
            .Select(f => f.Replace('\\', '/'))
            .Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal))
            .Where(f => f.EndsWith(".css", StringComparison.Ordinal)
                || (!f.Contains("/wwwroot/lib/", StringComparison.Ordinal)
                    && (f.EndsWith(".cshtml", StringComparison.Ordinal)
                        || f.EndsWith(".js", StringComparison.Ordinal)
                        || f.EndsWith(".cs", StringComparison.Ordinal))));
    }
}
