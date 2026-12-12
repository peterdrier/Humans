using NodaTime;

namespace Humans.Finance.Models;

internal sealed record TaxFormsVm(
    int Year, int Quarter, int CurrentYear, LocalDate From, LocalDate To, LocalDate? Through, Instant? SyncedAt,
    string? Unavailable, IReadOnlyList<string> Warnings, IReadOnlyList<TaxBox> Boxes,
    IReadOnlyList<TaxBreakdown> Breakdown, IReadOnlyList<TaxQuarter> Quarters);

internal sealed record TaxBox(string Model, string Box, string Label, decimal? Amount);

internal sealed record TaxQuarter(int Quarter, decimal? Output, decimal? Input, decimal? Retained)
{
    public decimal? Result => Output - Input;
}

internal sealed record TaxBreakdown(string Group, string Boxes, string Label, decimal? Basis, decimal Tax,
    IReadOnlyList<TaxPosting> Postings);

internal sealed record TaxPosting(LocalDate Day, int Entry, int Account, decimal? Basis, decimal Tax);
