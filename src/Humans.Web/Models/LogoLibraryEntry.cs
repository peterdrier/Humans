using NodaTime;
using NodaTime.Text;

namespace Humans.Web.Models;

/// <summary>
/// One drawing in the logo library: wwwroot/img/logo-library/&lt;Slug&gt;/entry.json beside its logo.svg,
/// written by the /redraw-logo skill. Effort and Brief are null for rounds drawn before they were recorded.
/// Live is the month the drawing became the site's logo, null if it never did.
/// </summary>
public sealed record LogoLibraryEntry
{
    public string Slug { get; init; } = string.Empty;
    public string Date { get; init; } = string.Empty;
    public string Family { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string? Effort { get; init; }
    public string? Brief { get; init; }
    public string? Live { get; init; }
    public YearMonth? LiveMonth => Live is not null && YearMonthPattern.Iso.Parse(Live) is { Success: true } parsed ? parsed.Value : null;
    public IReadOnlyDictionary<string, string> Notes { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public LogoRunStats? Stats { get; init; }

    public string NotesIn(string cultureCode) =>
        Notes.GetValueOrDefault(cultureCode) ?? Notes.GetValueOrDefault("en") ?? string.Empty;
}

/// <summary>
/// What the drawing run cost, from stats.json beside entry.json (written by the /redraw-logo skill's stats.py).
/// Any part can be null: older runs have no record, and unpriced models have no cost.
/// </summary>
public sealed record LogoRunStats
{
    public double? Minutes { get; init; }
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
    public long? CacheReadTokens { get; init; }
    public long? CacheWriteTokens { get; init; }
    public decimal? CostUsd { get; init; }
}

/// <summary>
/// One row of img/logo-library/models.json: when a model was first released. The file's order breaks
/// ties between models released the same day, smallest model first.
/// </summary>
public sealed record LogoModelRelease
{
    public string Family { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Released { get; init; } = string.Empty;
}

/// <summary>One model and version in the museum: its drawings at each effort, lowest first.</summary>
public sealed record LogoMuseumRow(string Family, string Model, string Version, LocalDate? Released, IReadOnlyList<LogoLibraryEntry> Entries);

/// <summary>/About/Logos: the logos the site has worn, then every drawing by model release.</summary>
public sealed record LogoLibraryViewModel(IReadOnlyList<LogoLibraryEntry> History, IReadOnlyList<LogoMuseumRow> Museum, string? Brief);
