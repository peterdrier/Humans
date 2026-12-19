using AwesomeAssertions;
using Humans.Development.Services;

namespace Humans.Development.Tests;

/// <summary>/Development/ScreenRules: the embedded rules file, and a do and a don't (or a reason) for every look rule.</summary>
public class ScreenRulesGuideTests
{
    [HumansFact]
    public void Sections_EmbeddedFile_NumbersRulesFromOneWithoutGaps()
    {
        var numbers = ScreenRulesFile.Rules.Select(r => int.Parse(r.Number.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture)).ToList();

        // A rule added later sits with its topic, so the file is not in number order.
        numbers.Should().NotBeEmpty();
        numbers.Order().Should().Equal(Enumerable.Range(1, numbers.Count));
    }

    [HumansFact]
    public void LookRules_EachHasExampleOrReason()
    {
        var missing = ScreenRulesFile.Rules
            .Where(r => r.IsLook && !ScreenRulesGuide.Examples.Contains(r.Number) && !ScreenRulesGuide.NotShown.ContainsKey(r.Number))
            .Select(r => r.Number).ToList();

        missing.Should().BeEmpty($"each look rule needs Views/ScreenRules/Examples/_R<n>.cshtml or a ScreenRulesGuide.NotShown reason; missing: {string.Join(", ", missing)}");
    }

    [HumansFact]
    public void Guide_NamesOnlyLookRulesOfTheFile()
    {
        var look = ScreenRulesFile.Rules.Where(r => r.IsLook).Select(r => r.Number).ToHashSet(StringComparer.Ordinal);

        ScreenRulesGuide.Examples.Should().OnlyContain(n => look.Contains(n), "an example names a look rule the file has");
        ScreenRulesGuide.NotShown.Keys.Should().OnlyContain(n => look.Contains(n), "a reason names a look rule the file has");
    }

    [HumansFact]
    public void Guide_RuleWithExample_HasNoNotShownReason()
    {
        ScreenRulesGuide.NotShown.Keys.Intersect(ScreenRulesGuide.Examples, StringComparer.Ordinal).Should().BeEmpty();
    }

    [HumansFact]
    public void Parse_WrappedRule_KeepsTrailingTagsApart()
    {
        const string file = """
            ## Words

            - R1. Dates come from `ToDate()`, in the reader's
              culture. `lint` `read`
            - R2. Plain words. `look`

            ## Notes

            Not a rule.
            """;

        var sections = ScreenRulesFile.Parse(new StringReader(file));

        sections.Should().ContainSingle();
        sections[0].Slug.Should().Be("words");
        sections[0].Rules[0].Text.Should().Be("Dates come from `ToDate()`, in the reader's culture.");
        sections[0].Rules[0].Tags.Should().Equal("lint", "read");
        sections[0].Rules[1].IsLook.Should().BeTrue();
    }

    [HumansFact]
    public void Pieces_MarkdownLink_ReducesToMarkedCode()
    {
        var pieces = ScreenRulesFile.Pieces("See [`DESIGN.md`](DESIGN.md) now.").ToList();

        pieces.Should().Equal(("See ", false), ("DESIGN.md", true), (" now.", false));
    }
}
