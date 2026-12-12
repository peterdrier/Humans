using Humans.LLMs.Contracts;

namespace Humans.LLMs.Services;

/// <summary>
/// One model Anthropic serves, in a <c>Family</c> (fable, mythos, opus, sonnet, haiku). <c>Current</c> marks the one model
/// of the family a default resolves to. No <c>Efforts</c> means the model takes no effort level (priced for call history).
/// </summary>
internal sealed record LLMModelRow(
    string Id,
    string Family,
    string DisplayName,
    IReadOnlyList<string> Efforts,
    string? DefaultEffort,
    decimal Input,
    decimal Output,
    decimal CacheRead,
    bool Current = false,
    string? Note = null);

/// <summary>
/// The model families and effort levels an admin can pick on <c>/LLMs</c>, and the per-1M-token prices spend estimates
/// use. When a new model ships, add its row and move <c>Current</c> to it: every default follows. Anthropic publishes no
/// catalog or pricing API, so this is a code change. Cache writes are not priced: callers count them as input.
/// Sources, as of 2026-12-07 (the weekly dependency job checks this file against them):
/// https://platform.claude.com/docs/en/about-claude/models/overview,
/// https://platform.claude.com/docs/en/about-claude/pricing,
/// https://platform.claude.com/docs/en/build-with-claude/effort.
/// </summary>
internal static class LLMModelCatalog
{
    /// <summary>Weakest to strongest, the order "nearest effort" is measured in.</summary>
    internal static readonly string[] EffortLevels = ["low", "medium", "high", "xhigh", "max"];

    private static readonly string[] NoXhigh = ["low", "medium", "high", "max"];

    private const string Limited = "Limited availability: verified organizations only.";

    internal static readonly IReadOnlyList<LLMModelRow> Models =
    [
        new("claude-fable-5-2", "fable", "Claude Fable 5.2", EffortLevels, "high", 8m, 40m, 0.20m, Current: true),
        new("claude-fable-5-1", "fable", "Claude Fable 5.1", EffortLevels, "high", 10m, 50m, 0.25m),
        new("claude-fable-5", "fable", "Claude Fable 5", EffortLevels, "high", 10m, 50m, 1.00m),
        new("claude-mythos-5-2", "mythos", "Claude Mythos 5.2", EffortLevels, "high", 8m, 40m, 0.20m, Current: true, Note: Limited),
        new("claude-mythos-5-1", "mythos", "Claude Mythos 5.1", EffortLevels, "high", 10m, 50m, 0.25m, Note: Limited),
        new("claude-mythos-5", "mythos", "Claude Mythos 5", EffortLevels, "high", 10m, 50m, 1.00m, Note: Limited),
        new("claude-opus-5-5", "opus", "Claude Opus 5.5", EffortLevels, "medium", 4m, 20m, 0.20m, Current: true),
        new("claude-opus-5", "opus", "Claude Opus 5", EffortLevels, "high", 5m, 25m, 0.50m),
        new("claude-opus-4-8", "opus", "Claude Opus 4.8", EffortLevels, "high", 5m, 25m, 0.50m),
        new("claude-opus-4-7", "opus", "Claude Opus 4.7", EffortLevels, "high", 5m, 25m, 0.50m),
        new("claude-opus-4-6", "opus", "Claude Opus 4.6", NoXhigh, "high", 5m, 25m, 0.50m),
        new("claude-sonnet-5-5", "sonnet", "Claude Sonnet 5.5", EffortLevels, "high", 2m, 10m, 0.10m, Current: true),
        new("claude-sonnet-5", "sonnet", "Claude Sonnet 5", EffortLevels, "high", 2m, 10m, 0.20m),
        new("claude-sonnet-4-6", "sonnet", "Claude Sonnet 4.6", NoXhigh, "high", 3m, 15m, 0.30m),
        new("claude-haiku-5-5", "haiku", "Claude Haiku 5.5", EffortLevels, "medium", 0.10m, 0.50m, 0.01m, Current: true,
            Note: "Prices are for prompts up to 100K tokens; longer prompts bill at $0.50 input / $2.50 output."),

        // Priced for call history only: deprecated, retired, or without effort support.
        new("claude-opus-4-5", "opus", "Claude Opus 4.5", [], null, 5m, 25m, 0.50m, Note: "Deprecated."),
        new("claude-opus-4-1", "opus", "Claude Opus 4.1", [], null, 15m, 75m, 1.50m, Note: "Retired."),
        new("claude-opus-4", "opus", "Claude Opus 4", [], null, 15m, 75m, 1.50m, Note: "Retired."),
        new("claude-sonnet-4-5", "sonnet", "Claude Sonnet 4.5", [], null, 3m, 15m, 0.30m, Note: "Retired."),
        new("claude-sonnet-4", "sonnet", "Claude Sonnet 4", [], null, 3m, 15m, 0.30m, Note: "Retired."),
        new("claude-haiku-4-5", "haiku", "Claude Haiku 4.5", [], null, 1m, 5m, 0.10m, Note: "No effort support."),
    ];

    /// <summary>What an unknown model is priced at.</summary>
    private const string FallbackPriceId = "claude-sonnet-4-6";

    /// <summary>The model each family's default resolves to today; what an admin picks from.</summary>
    internal static IEnumerable<LLMModelRow> CurrentModels => Models.Where(m => m.Current);

    /// <summary>The current model of <paramref name="family"/>, or null when it is not a family.</summary>
    internal static LLMModelRow? FindCurrent(string family) =>
        CurrentModels.FirstOrDefault(m => string.Equals(m.Family, family, StringComparison.Ordinal));

    /// <summary>
    /// The family a stored default names: a family itself, or a model id saved before defaults were families (any
    /// catalog model, so an old pin rolls forward with its family). Null for anything else, such as a retired model.
    /// </summary>
    internal static string? FamilyOf(string stored) =>
        FindCurrent(stored)?.Family
        ?? Models.FirstOrDefault(m => string.Equals(m.Id, stored, StringComparison.Ordinal))?.Family;

    /// <summary>The level in <paramref name="model"/>'s list closest to <paramref name="effort"/>; the lower one on a tie.</summary>
    internal static string NearestEffort(LLMModelRow model, string effort)
    {
        var wanted = Array.IndexOf(EffortLevels, effort);
        return model.Efforts.OrderBy(e => Math.Abs(Array.IndexOf(EffortLevels, e) - wanted)).First();
    }

    /// <summary>True when <paramref name="model"/> is in the catalog and accepts <paramref name="effort"/>.</summary>
    internal static bool IsValidPair(string model, string effort) =>
        Models.FirstOrDefault(m => string.Equals(m.Id, model, StringComparison.Ordinal))
            ?.Efforts.Contains(effort, StringComparer.Ordinal) == true;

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
