using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Humans.Web.Tests.Views;

/// <summary>
/// <c>wwwroot/lib/&lt;name&gt;/&lt;version&gt;/</c> is served with a one-year immutable cache, so changed files need a
/// new folder (and so a new URL), and every reference must follow it.
/// </summary>
public partial class VendoredAssetTests
{
    private static readonly Dictionary<string, string> Fingerprints = new(StringComparer.Ordinal)
    {
        ["bootstrap/5.3.3"] = "b5eb7c1b1226bd12",
        ["chart.js/4.5.1"] = "106126799d41cd1b",
        ["d3/7.9.0"] = "50436bdd9e085efb",
        ["dompurify/3.1.7"] = "a12df03029b5d2db",
        ["easymde/2.21.0"] = "4bfb02e44feb1341",
        ["flag-icons/7.2.3"] = "8b6c3ec4f36bca22",
        ["flatpickr/4.6.13"] = "69f16a5016de4232",
        ["font-awesome/6.5.1"] = "e19cf4f328abf11e",
        ["google-fonts/2026-12-11"] = "1f32d83520f6c6a6",
        ["jquery-validate/1.21.0"] = "21c50bfcd7e73b29",
        ["jquery-validation-unobtrusive/4.0.0"] = "e237a9e36a9bdd2f",
        ["jquery/3.7.1"] = "7ddcc37c2968ab4b",
        ["mapbox-gl-draw/1.5.1"] = "a43b53f004ee32f2",
        ["maplibre-gl/5.20.1"] = "653ed917f67cf4a3",
        ["marked/14.1.4"] = "c3cd2d7d19d6fbcf",
        ["markerclusterer/2.6.2"] = "7b4c7f6de812b442",
        ["signalr/8.0.7"] = "15a3e2609c7d0ada",
        ["tom-select/2.4.3"] = "1251b7f11c71b08c",
        ["turf/7.1.0"] = "387fcf57a55c4d06",
        ["upsetjs/1.11.0"] = "3a0ed784a50ef717",
        ["venn.js/1.4.2"] = "e6c159e584f76c2c",
        ["zxing-browser/0.1.5"] = "9a98233d49009074",
    };

    // "~/lib/…", "/lib/…" or "../lib/…" opening a string or url().
    [GeneratedRegex("""["'(](?:~|\.\.)?/lib/(?<path>[^"'()?#\s]+)""", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex LibReference();

    [HumansFact]
    public void VersionFolder_Content_MatchesFingerprint()
    {
        var lib = Path.Combine(SrcRoot(), "Humans.Web", "wwwroot", "lib");

        var actual = Directory.EnumerateFiles(lib, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(lib, f).Replace('\\', '/'))
            .GroupBy(f => string.Join('/', f.Split('/').Take(2)), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Fingerprint(lib, g), StringComparer.Ordinal);

        actual.Should().BeEquivalentTo(Fingerprints,
            "browsers keep /lib/ files for a year: put changed files in a new version folder, then record it here");
    }

    [HumansFact]
    public void LibReference_Target_Exists()
    {
        var src = SrcRoot();
        var lib = Path.Combine(src, "Humans.Web", "wwwroot", "lib");

        var references = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
            .Select(f => f.Replace('\\', '/'))
            .Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal)
                && !f.Contains("/wwwroot/lib/", StringComparison.Ordinal)
                && (f.EndsWith(".cshtml", StringComparison.Ordinal) || f.EndsWith(".css", StringComparison.Ordinal)
                    || f.EndsWith(".js", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)))
            .SelectMany(f => LibReference().Matches(File.ReadAllText(f)).Select(m => (File: f, Path: m.Groups["path"].Value)))
            .ToList();

        references.Should().NotBeEmpty();
        references.Where(r => !File.Exists(Path.Combine(lib, r.Path))).Should().BeEmpty();
    }

    private static string Fingerprint(string lib, IEnumerable<string> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file + "\0"));
            hash.AppendData(SHA256.HashData(File.ReadAllBytes(Path.Combine(lib, file))));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }

    private static string SrcRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Humans.slnx")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? AppContext.BaseDirectory, "src");
    }
}
