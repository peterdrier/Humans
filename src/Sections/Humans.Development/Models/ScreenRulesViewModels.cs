using Humans.Development.Services;

namespace Humans.Development.Models;

/// <summary>One section of /Development/ScreenRules: its look rules with an example, then every other rule as a list.</summary>
internal sealed class ScreenRulesPageViewModel
{
    public required IReadOnlyList<ScreenRuleSection> Sections { get; init; }
    public required ScreenRuleSection Current { get; init; }

    public IReadOnlyList<ScreenRule> Shown =>
        [.. Current.Rules.Where(static r => r.IsLook && ScreenRulesGuide.Examples.Contains(r.Number))];

    public IReadOnlyList<ScreenRule> Listed =>
        [.. Current.Rules.Where(static r => !r.IsLook || !ScreenRulesGuide.Examples.Contains(r.Number))];

    public ScreenRuleSection? Previous => Neighbour(-1);
    public ScreenRuleSection? Next => Neighbour(1);

    private ScreenRuleSection? Neighbour(int step)
    {
        var i = Sections.ToList().IndexOf(Current) + step;
        return i >= 0 && i < Sections.Count ? Sections[i] : null;
    }
}

/// <summary>The do or the don't of one rule. The example view sets <see cref="Why"/> while rendering its don't.</summary>
internal sealed class RuleExampleSide(bool isDo)
{
    public bool Do { get; } = isDo;

    /// <summary>One short line under the don't: what is wrong in it.</summary>
    public string? Why { get; set; }

    /// <summary>False for an example that is itself a card: a frame round it would put a card in a box (R4).</summary>
    public bool Framed { get; set; } = true;

    /// <summary>An element id unique to this side, since each example renders twice on the page.</summary>
    public string Id(string name) => Do ? $"{name}-do" : $"{name}-dont";
}

/// <summary>A date formatter whose output another formatter repeats.</summary>
internal enum FormatOverlap { SameOutput }

/// <summary>A language with no missing keys.</summary>
internal enum TranslationState { Complete }

/// <summary>Sample states for the palette page's table specimen.</summary>
internal enum PaletteMemberState { Active, Pending, Suspended }

/// <summary>The label over each side of an example, shown with <c>&lt;status-badge&gt;</c>.</summary>
internal enum RuleVerdict
{
    Do,
    Dont,
}
