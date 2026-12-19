namespace Humans.Base.Interfaces;

/// <summary>
/// The backfills a section owns: operator-run copies from a legacy shape into the
/// section's own, listed and applied from <c>/Debug/Backfills</c> and reported by the
/// anonymous <c>/api/backfills</c> status endpoint.
/// </summary>
/// <remarks>
/// The review → confirm admin screen that memory/process/no-data-backfills.md requires, in
/// one place for every section. Operators apply a registered backfill.
/// Once production reports it done its retirement PR deletes it. Start-up cannot run it, so the PR
/// registers a retired handover under its key where plain SQL can express the copy, and otherwise lists it
/// as a checkpoint in docs/architecture/database-changes.md, where other deployments stop to apply it.
/// The delegates resolve the owning section's own services, so the copy stays inside the
/// owner and the host only calls this interface.
/// </remarks>
public interface ISectionBackfills : ISectionContribution
{
    /// <summary>The section's registered backfills.</summary>
    IEnumerable<Backfill> Backfills();
}

/// <summary>One registered backfill.</summary>
/// <param name="Key">Stable, published id, section-first: <c>finance.iban-to-payment-details</c>.</param>
/// <param name="Section">The owning section's name.</param>
/// <param name="Title">What the copy does, for the operator.</param>
/// <param name="Retires">What the retirement PR deletes once the backfill reports done.</param>
/// <param name="Status">Every row still pending, resolved from the request's services.</param>
/// <param name="Apply">Runs the copy for the acting admin; returns the rows written. Idempotent:
/// a second apply finds nothing pending.</param>
public sealed record Backfill(
    string Key,
    string Section,
    string Title,
    string Retires,
    Func<IServiceProvider, CancellationToken, Task<BackfillStatus>> Status,
    Func<IServiceProvider, Guid, CancellationToken, Task<int>> Apply);

/// <summary>
/// What a backfill has left to do: every pending row, with the values the copy will write,
/// so the operator sees each one before confirming. No sampling or paging — the dataset fits in RAM.
/// </summary>
/// <param name="Columns">Headings for each row's cells.</param>
/// <param name="PendingRows">One entry per pending row, cells in <paramref name="Columns"/> order.</param>
public sealed record BackfillStatus(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> PendingRows)
{
    /// <summary>How many rows are still pending.</summary>
    public int Pending => PendingRows.Count;

    /// <summary>True once nothing is pending.</summary>
    public bool Done => Pending == 0;
}
