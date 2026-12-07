using Humans.LLMs.Contracts;

namespace Humans.LLMs.Services;

/// <summary>One model Anthropic serves. No <c>Efforts</c> means it is priced for call history but not selectable.</summary>
internal sealed record LLMModelRow(
    string Id,
    string DisplayName,
    IReadOnlyList<string> Efforts,
    string? DefaultEffort,
    decimal Input,
    decimal Output,
    decimal CacheRead,
    string? Note = null);

/// <summary>
/// The models and effort levels an admin can pick on <c>/LLMs</c>, and the per-1M-token prices spend estimates use.
/// Anthropic publishes no catalog or pricing API, so a new model or price lands here by hand. Cache writes are not
/// priced: callers count them as input.
/// Sources, as of 2026-12-07 (the weekly dependency job checks this file against them):
/// https://platform.claude.com/docs/en/about-claude/models/overview,
/// https://platform.claude.com/docs/en/about-claude/pricing,
/// https://platform.claude.com/docs/en/build-with-claude/effort.
/// </summary>
internal static class LLMModelCatalog
{
    private static readonly string[] All = ["low", "medium", "high", "xhigh", "max"];
    private static readonly string[] NoXhigh = ["low", "medium", "high", "max"];

    private const string Limited = "Limited availability: verified organizations only.";

    internal static readonly IReadOnlyList<LLMModelRow> Models =
    [
        new("claude-fable-5-2", "Claude Fable 5.2", All, "high", 8m, 40m, 0.20m),
        new("claude-fable-5-1", "Claude Fable 5.1", All, "high", 10m, 50m, 0.25m),
        new("claude-fable-5", "Claude Fable 5", All, "high", 10m, 50m, 1.00m),
        new("claude-mythos-5-2", "Claude Mythos 5.2", All, "high", 8m, 40m, 0.20m, Limited),
        new("claude-mythos-5-1", "Claude Mythos 5.1", All, "high", 10m, 50m, 0.25m, Limited),
        new("claude-mythos-5", "Claude Mythos 5", All, "high", 10m, 50m, 1.00m, Limited),
        new("claude-opus-5-5", "Claude Opus 5.5", All, "medium", 4m, 20m, 0.20m),
        new("claude-opus-5", "Claude Opus 5", All, "high", 5m, 25m, 0.50m),
        new("claude-opus-4-8", "Claude Opus 4.8", All, "high", 5m, 25m, 0.50m),
        new("claude-opus-4-7", "Claude Opus 4.7", All, "high", 5m, 25m, 0.50m),
        new("claude-opus-4-6", "Claude Opus 4.6", NoXhigh, "high", 5m, 25m, 0.50m),
        new("claude-sonnet-5-5", "Claude Sonnet 5.5", All, "high", 2m, 10m, 0.10m),
        new("claude-sonnet-5", "Claude Sonnet 5", All, "high", 2m, 10m, 0.20m),
        new("claude-sonnet-4-6", "Claude Sonnet 4.6", NoXhigh, "high", 3m, 15m, 0.30m),
        new("claude-haiku-5-5", "Claude Haiku 5.5", All, "medium", 0.10m, 0.50m, 0.01m,
            "Prices are for prompts up to 100K tokens; longer prompts bill at $0.50 input / $2.50 output."),

        // Priced for call history only: deprecated, retired, or without effort support.
        new("claude-opus-4-5", "Claude Opus 4.5", [], null, 5m, 25m, 0.50m, "Deprecated."),
        new("claude-opus-4-1", "Claude Opus 4.1", [], null, 15m, 75m, 1.50m, "Retired."),
        new("claude-opus-4", "Claude Opus 4", [], null, 15m, 75m, 1.50m, "Retired."),
        new("claude-sonnet-4-5", "Claude Sonnet 4.5", [], null, 3m, 15m, 0.30m, "Retired."),
        new("claude-sonnet-4", "Claude Sonnet 4", [], null, 3m, 15m, 0.30m, "Retired."),
        new("claude-haiku-4-5", "Claude Haiku 4.5", [], null, 1m, 5m, 0.10m, "No effort support."),
    ];

    /// <summary>What an unknown model is priced at.</summary>
    private const string FallbackPriceId = "claude-sonnet-4-6";

    /// <summary>The models an admin can pick, each with its valid effort levels.</summary>
    internal static IEnumerable<LLMModelRow> Selectable => Models.Where(m => m.Efforts.Count > 0);

    /// <summary>The selectable model with exactly this id, or null.</summary>
    internal static LLMModelRow? FindSelectable(string model) =>
        Selectable.FirstOrDefault(m => string.Equals(m.Id, model, StringComparison.Ordinal));

    /// <summary>True when <paramref name="model"/> is selectable and accepts <paramref name="effort"/>.</summary>
    internal static bool IsValidPair(string model, string effort) =>
        FindSelectable(model)?.Efforts.Contains(effort, StringComparer.Ordinal) == true;

    /// <summary>
    /// A model id is a catalog id, optionally followed by an 8-digit snapshot date (<c>claude-opus-4-20250514</c>).
    /// Anything else, such as a newer <c>claude-opus-5-6</c>, is unknown rather than priced as its neighbor.
    /// </summary>
    internal static LLMModelPrice GetPrice(string model)
    {
        var row = Models.FirstOrDefault(m => IsSnapshotOf(model, m.Id))
                  ?? Models.First(m => string.Equals(m.Id, FallbackPriceId, StringComparison.Ordinal));
        return new LLMModelPrice(row.Input, row.Output, row.CacheRead);
    }

    private static bool IsSnapshotOf(string model, string id)
    {
        if (!model.StartsWith(id, StringComparison.OrdinalIgnoreCase)) return false;
        var rest = model.AsSpan(id.Length);
        return rest.IsEmpty || (rest.Length == 9 && rest[0] == '-' && rest[1..].IndexOfAnyExceptInRange('0', '9') < 0);
    }
}
