using System.Text;
using System.Text.RegularExpressions;

namespace Humans.Development.Services;

/// <summary>One rule of <c>docs/design/screen-rules.md</c>: "R24", its words without the check tags, and the tags.</summary>
internal sealed record ScreenRule(string Number, string Text, IReadOnlyList<string> Tags)
{
    public bool IsLook => Tags.Contains(ScreenRulesFile.Look, StringComparer.Ordinal);
}

/// <summary>A section of the rules file that holds numbered rules ("Buttons and actions").</summary>
internal sealed record ScreenRuleSection(string Name, string Slug, IReadOnlyList<ScreenRule> Rules);

/// <summary>
/// <c>docs/design/screen-rules.md</c>, embedded in this assembly and parsed once, so /Development/ScreenRules shows the file's own
/// words. A rule is a <c>- R&lt;n&gt;. </c> line plus its indented continuation lines; its tags are the backticked words ending it.
/// </summary>
internal static partial class ScreenRulesFile
{
    public const string Look = "look";

    private const RegexOptions Options = RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking;

    private static readonly string[] KnownTags = ["lint", "test", "measured", Look, "use", "read"];

    private static readonly Lazy<IReadOnlyList<ScreenRuleSection>> Parsed = new(Load);

    public static IReadOnlyList<ScreenRuleSection> Sections => Parsed.Value;

    public static IEnumerable<ScreenRule> Rules => Sections.SelectMany(static s => s.Rules);

    /// <summary>A rule's words cut at its backticks, markdown links reduced to their text: code runs come back with <c>IsCode</c>.</summary>
    public static IEnumerable<(string Text, bool IsCode)> Pieces(string text) =>
        MarkdownLink().Replace(text, "${text}").Split('`')
            .Select(static (piece, i) => (piece, i % 2 == 1))
            .Where(static p => p.piece.Length > 0);

    internal static IReadOnlyList<ScreenRuleSection> Parse(TextReader reader)
    {
        var sections = new List<ScreenRuleSection>();
        string? name = null;
        var rules = new List<ScreenRule>();
        string? number = null;
        var words = new StringBuilder();

        void EndRule()
        {
            if (number is not null)
                rules.Add(Build(number, words.ToString()));
            number = null;
            words.Clear();
        }

        void EndSection()
        {
            EndRule();
            if (name is not null && rules.Count > 0)
                sections.Add(new ScreenRuleSection(name, Slug(name), rules));
            rules = [];
        }

        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                EndSection();
                name = line[3..].Trim();
            }
            else if (RuleLine().Match(line) is { Success: true } rule)
            {
                EndRule();
                number = rule.Groups["number"].Value;
                words.Append(rule.Groups["words"].Value);
            }
            else if (number is not null && line.StartsWith("  ", StringComparison.Ordinal))
            {
                words.Append(' ').Append(line.Trim());
            }
            else
            {
                EndRule();
            }
        }

        EndSection();
        return sections;
    }

    private static IReadOnlyList<ScreenRuleSection> Load()
    {
        using var stream = typeof(ScreenRulesFile).Assembly.GetManifestResourceStream("screen-rules.md")
                           ?? throw new InvalidOperationException("screen-rules.md is not embedded in Humans.Development.");
        using var reader = new StreamReader(stream);
        return Parse(reader);
    }

    private static ScreenRule Build(string number, string words)
    {
        var text = words.TrimEnd();
        var tags = new List<string>();
        while (TrailingTag().Match(text) is { Success: true } tag && KnownTags.Contains(tag.Groups["tag"].Value, StringComparer.Ordinal))
        {
            tags.Insert(0, tag.Groups["tag"].Value);
            text = text[..tag.Index].TrimEnd();
        }

        return new ScreenRule(number, text, tags);
    }

    /// <summary>"Buttons and actions" becomes "buttons-and-actions".</summary>
    private static string Slug(string name) =>
        NotSlug().Replace(name.ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex(@"^- (?<number>R\d+)\. (?<words>.*)$", Options)]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"`(?<tag>[a-z]+)`$", Options)]
    private static partial Regex TrailingTag();

    [GeneratedRegex(@"\[(?<text>[^\]]+)\]\([^)]+\)", Options)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex("[^a-z0-9]+", Options)]
    private static partial Regex NotSlug();
}
