using NodaTime;

namespace Humans.Finance.Models;

internal enum StatementMode { Standard, Spain }
internal enum StatementReport { Balance, Income, Cash, NetAssets }

internal sealed record StatementSource(int Account, string? Name, decimal Amount, int? Entry = null);

internal sealed record StatementRow(
    string Group, string Label, decimal? Amount, IReadOnlyList<StatementSource> Sources, bool Total = false);

internal sealed record StatementComparison(StatementRow Current, StatementRow? Prior);

internal sealed record ProductResult(string Product, decimal? Income, decimal? Recharged, decimal? Cost,
    decimal? Margin, IReadOnlyList<StatementSource> Sources);

internal sealed record StatementIssue(string Message, int? Account = null, int? Entry = null, decimal? Difference = null);

internal sealed record StatementPeriod(
    LocalDate From, LocalDate To, IReadOnlyList<StatementRow> Rows, IReadOnlyList<StatementIssue> Issues,
    IReadOnlyList<ProductResult> Products);

internal sealed record FinancialStatementsVm(
    LocalDate From, LocalDate To, LocalDate Today, Instant? SyncedAt,
    StatementMode Mode, StatementReport Report, StatementPeriod? Current, StatementPeriod? Prior,
    string? Unavailable, string? ComparisonUnavailable, IReadOnlyList<StatementIssue> MirrorIssues,
    IReadOnlyList<int> PastYears, string Period)
{
    public bool Annual => From.DayOfYear == 1 && To.Month == 12 && To.Day == 31 && From.Year == To.Year;

    public IReadOnlyList<StatementComparison> Comparisons =>
        Current?.Rows.Select((row, i) => new StatementComparison(row, Prior?.Rows[i]))
            .Where(p => p.Current.Total || p.Current.Amount != 0m || p.Current.Sources.Count > 0
                || p.Prior is { } prior && (prior.Amount != 0m || prior.Sources.Count > 0)).ToList() ?? [];
}
