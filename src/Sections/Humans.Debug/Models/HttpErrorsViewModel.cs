using Humans.Base.Interfaces;

namespace Humans.Debug.Models;

/// <summary>Per-code counts are lifetime totals that survive buffer eviction.</summary>
internal sealed record HttpErrorsViewModel(
    long TotalErrors,
    IReadOnlyList<HttpErrorCountRow> LifetimeCounts,
    IReadOnlyList<ClientErrorEntry> Entries);

internal sealed record HttpErrorCountRow(int StatusCode, long Count);
