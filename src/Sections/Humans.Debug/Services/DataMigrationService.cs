using Humans.Audit.Contracts;
using Humans.Base.Interfaces;

namespace Humans.Debug.Services;

internal sealed record DataMigrationReport(DataMigration Migration, DataMigrationStatus Status);

/// <summary>
/// The copy runs in the owning section's delegate; this only calls it with the request's services and writes the
/// <see cref="DebugAuditActions.DataMigrationApplied"/> entry.
/// </summary>
internal sealed class DataMigrationService(
    IEnumerable<ISectionDataMigrations> contributions,
    IEnumerable<ISectionSqlCopies> sqlCopies,
    IServiceProvider services,
    IAuditLogService audit,
    ILogger<DataMigrationService> logger)
{
    /// <summary>
    /// The sections’ contributed migration definitions, and their SQL copies until each is retired: from then on
    /// start-up runs a copy and the button is gone.
    /// </summary>
    public IReadOnlyList<DataMigration> All() =>
    [
        .. contributions.SelectMany(c => c.Migrations()),
        .. sqlCopies.SelectMany(c => c.SqlCopies()).Where(copy => !copy.Retired).Select(copy => copy.AsDataMigration()),
    ];

    public async Task<IReadOnlyList<DataMigrationReport>> GetReportsAsync(CancellationToken ct = default)
    {
        var reports = new List<DataMigrationReport>();
        foreach (var migration in All())
        {
            reports.Add(new DataMigrationReport(migration, await migration.Status(services, ct)));
        }
        return reports;
    }

    /// <summary>Returns the rows written, or <c>null</c> when no migration has that key.</summary>
    public async Task<int?> ApplyAsync(string key, Guid actorUserId, CancellationToken ct = default)
    {
        var migration = All().FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.Ordinal));
        if (migration is null)
            return null;

        var rows = await migration.Apply(services, actorUserId, ct);

        await audit.LogAsync(
            DebugAuditActions.DataMigrationApplied, "DataMigration", Guid.Empty,
            $"Data migration {migration.Key} ({migration.Section}) applied: {rows} row(s) written",
            actorUserId);
        logger.LogInformation(
            "Data migration {Key} applied by {ActorUserId}: {Rows} row(s) written",
            migration.Key, actorUserId, rows);

        return rows;
    }
}
