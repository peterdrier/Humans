using NodaTime;

namespace Humans.EarlyEntry.Models;

internal sealed record EarlyEntryRosterRowVm(
    Guid UserId,
    string LegalName,
    LocalDate EarliestEntryDate,
    IReadOnlyList<string> Sources,
    bool HasMultiple);

/// <summary>What a roster row needs a look at, shown with <c>&lt;status-badge&gt;</c>.</summary>
internal enum EarlyEntryFlag
{
    MultipleSources,
}

/// <summary>The roster page and its download: the date range asked for, and what falls inside it.</summary>
internal sealed record EarlyEntryRosterPageVm(
    LocalDate? From,
    LocalDate? To,
    IReadOnlyList<EarlyEntryArrivalDay> Days,
    IReadOnlyList<EarlyEntryRosterRowVm> Rows)
{
    public bool IsFiltered => From is not null || To is not null;
}
