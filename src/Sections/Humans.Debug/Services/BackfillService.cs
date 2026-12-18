using Humans.Audit.Contracts;
using Humans.Base.Interfaces;

namespace Humans.Debug.Services;

internal sealed record BackfillReport(Backfill Backfill, BackfillStatus Status);

/// <summary>
/// The copy runs in the owning section's delegate; this only calls it with the request's services and writes the
/// <see cref="DebugAuditActions.BackfillApplied"/> entry.
/// </summary>
internal sealed class BackfillService(
    IEnumerable<ISectionBackfills> contributions,
    IEnumerable<ISectionHandovers> handovers,
    IServiceProvider services,
    IAuditLogService audit,
    ILogger<BackfillService> logger)
{
    /// <summary>
    /// The sections’ contributed backfill definitions, and their handovers until each is retired: from then on
    /// start-up runs a handover and the button is gone.
    /// </summary>
    public IReadOnlyList<Backfill> All() =>
    [
        .. contributions.SelectMany(c => c.Backfills()),
        .. handovers.SelectMany(c => c.Handovers()).Where(handover => !handover.Retired).Select(handover => handover.AsBackfill()),
    ];

    public async Task<IReadOnlyList<BackfillReport>> GetReportsAsync(CancellationToken ct = default)
    {
        var reports = new List<BackfillReport>();
        foreach (var backfill in All())
        {
            reports.Add(new BackfillReport(backfill, await backfill.Status(services, ct)));
        }
        return reports;
    }

    /// <summary>Returns the rows written, or <c>null</c> when no backfill has that key.</summary>
    public async Task<int?> ApplyAsync(string key, Guid actorUserId, CancellationToken ct = default)
    {
        var backfill = All().FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.Ordinal));
        if (backfill is null)
            return null;

        var rows = await backfill.Apply(services, actorUserId, ct);

        await audit.LogAsync(
            DebugAuditActions.BackfillApplied, "DataMigration", Guid.Empty,
            $"Backfill {backfill.Key} ({backfill.Section}) applied: {rows} row(s) written",
            actorUserId);
        logger.LogInformation(
            "Backfill {Key} applied by {ActorUserId}: {Rows} row(s) written",
            backfill.Key, actorUserId, rows);

        return rows;
    }
}
