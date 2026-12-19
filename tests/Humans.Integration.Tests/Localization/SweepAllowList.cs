using System.Globalization;
using System.Text.RegularExpressions;
using Humans.Base.Extensions;
using NodaTime;
using Npgsql;

namespace Humans.Integration.Tests.Localization;

/// <summary>
/// Unbracketed text on a public page that is not a missing translation: data, names, and content that is English or
/// untranslated on purpose.
/// </summary>
internal sealed partial class SweepAllowList
{
    /// <summary>Pages that are English by decision (Tour.md; localization-admin-exempt for the logo library).</summary>
    private static readonly HashSet<string> EnglishOnlyUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Tour", "/About/Logos",
    };

    /// <summary>Parts of a page that are not ours to translate.</summary>
    private static readonly Dictionary<string, string> SkippedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        // Package, licence, ingredient and contributor names.
        ["/About"] = "table, ul.mb-0.small > li, .col-md-4 > h5, a[href^='https://github.com/']",
        ["/Account/Login"] = ".card.border-warning", // dev login, never in Production
        ["/Guide/GettingStarted"] = ".guide-content",
        ["/Guide"] = ".guide-content", // the handbook is English-only (Guide.md)
        ["/Home"] = "a[href='/Tour']", // the Tour card is English, like /Tour
    };

    /// <summary>
    /// The section "?" help dialog on every page: its title, guide, glossary and access table are English by decision
    /// (localization-admin-exempt, peterdrier/Humans#1576), like the Guide handbook. Its tab names stay checked.
    /// </summary>
    private const string HelpDialogContent = "[id^='sectionHelp-'] .modal-title, [id^='sectionHelp-'] .tab-content";

    /// <summary>
    /// Brands, licence names, markdown and recurrence-rule samples, and the tier names that are the same legal term in
    /// every language.
    /// </summary>
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "(AGPL-3.0).", "Alice", "Bob", "FREQ=WEEKLY;BYDAY=TU", "GNU Affero General Public License v3.0",
        "Anthropic (Claude)", "Asociado", "Colaborador", "Gmail (Google Workspace)", "Google Maps", "Google OAuth",
        "Google Workspace", "Holded", "MailerLite", "Nobodies Collective", "Stripe", "Ticket Tailor",
    };

    private static readonly string[] LanguageCodes = ["en", "es", "de", "fr", "it", "pt", "ca", "nl"];

    // Culture-formatted dates come out in English under the sweep's culture.
    private static readonly HashSet<string> DateWords = new(
        new[] { CultureInfo.GetCultureInfo("en").DateTimeFormat }
            .SelectMany(f => f.DayNames.Concat(f.AbbreviatedDayNames).Concat(f.MonthNames).Concat(f.AbbreviatedMonthNames))
            .Where(n => n.Length > 0),
        StringComparer.Ordinal);

    private readonly HashSet<string> _values;

    private SweepAllowList(HashSet<string> storedValues)
    {
        _values = storedValues;
        _values.UnionWith(Names);
        // Fixture text stored as JSON or rendered as a composite. Match whole values only.
        _values.UnionWith([
            "Screen introduction", "Screen poll", "Screen poll-draft", "Screen question", "❓ Screen question",
            "Screen thanks", "Synthetic wording result", "Screen calendar — Dev Test Department",
            "Screen circle: Screen meeting", "62900177 · Screen supplies",
            "Synthetic voting notes", "1. Screen open motion", "2. Screen closed motion",
        ]);
        _values.UnionWith(DateTimeZoneProviders.Tzdb.Ids);
        _values.UnionWith(LanguageCodes.Select(c => c.ToDisplayLanguageName()));
        _values.UnionWith(LanguageCodes.Select(c => c.ToUpperInvariant()));
    }

    /// <summary>Everything stored as text counts as data: names, bios, team and category names.</summary>
    public static async Task<SweepAllowList> LoadAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);

        var columns = new List<(string Schema, string Table, string Column)>();
        await using (var command = new NpgsqlCommand(
            "SELECT table_schema, table_name, column_name FROM information_schema.columns "
            + "WHERE data_type IN ('text', 'character varying') "
            + "AND table_schema NOT IN ('pg_catalog', 'information_schema')",
            connection))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                columns.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (schema, table, column) in columns)
        {
            // Identifiers come from information_schema, quoted.
            await using var command = new NpgsqlCommand(
                $"SELECT DISTINCT \"{column}\" FROM \"{schema}\".\"{table}\" WHERE \"{column}\" IS NOT NULL",
                connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                values.Add(reader.GetString(0).Trim());
        }

        return new SweepAllowList(values);
    }

    public static bool IsEnglishOnly(string url) => EnglishOnlyUrls.Contains(url);

    public static string SkippedElementsFor(string url) =>
        SkippedElements.TryGetValue(url, out var page) ? $"{HelpDialogContent}, {page}" : HelpDialogContent;

    public bool Allows(string run)
    {
        var text = run.Trim().TrimEnd(':');
        return text.Count(char.IsLetter) == 1 // avatar initial
            || EmailOrUrl().IsMatch(text)
            || IsDate(text)
            || IsData(text);
    }

    private bool IsData(string text)
    {
        if (_values.Contains(text))
            return true;

        // "City, CC", and a first name followed by a last name.
        var parts = text.Contains(", ", StringComparison.Ordinal) ? text.Split(", ") : text.Split(' ');
        return parts.Length == 2 && parts.All(_values.Contains);
    }

    private static bool IsDate(string text)
    {
        var words = text.Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries);
        return words.Any(DateWords.Contains) && words.All(w => DateWords.Contains(w) || w.All(char.IsDigit));
    }

    [GeneratedRegex(@"^(\S+@\S+\.\S+|@\S+|https?://\S+|[a-z0-9-]+(\.[a-z0-9-]+)+(/\S*)?)$", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex EmailOrUrl();
}
