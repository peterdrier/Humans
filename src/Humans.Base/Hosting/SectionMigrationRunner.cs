using Humans.Base.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Humans.Base.Hosting;

/// <summary>Migrates a per-section DbContext with real-up baseline detection.</summary>
/// <remarks>
/// <para>
/// Each section context's baseline migration creates all its tables. On a database the deleted root
/// <c>HumansDbContext</c> chain provisioned they already exist, so executing the baseline would fail. Per context:
/// </para>
/// <list type="bullet">
/// <item>History has rows → apply what is pending.</item>
/// <item>History empty, sentinel table exists → record the baseline as applied WITHOUT executing it (through EF's own
/// <see cref="IHistoryRepository"/> script), then apply anything after it.</item>
/// <item>History empty, sentinel absent (a fresh database) → create the empty history table if missing, then apply
/// everything, executing the baseline.</item>
/// </list>
/// <para>
/// Idempotent: once the baseline row exists the first branch is taken forever. Only the baseline is ever
/// fake-applied.
/// </para>
/// <para>
/// Pending migrations are applied one at a time, each in its own transaction, and never through EF's
/// <c>MigrateAsync</c>: given a migration to stop at, that reverts every applied migration above it.
/// </para>
/// </remarks>
internal static class SectionMigrationRunner
{
    /// <summary>What one <see cref="MigrateAsync"/> call left behind.</summary>
    /// <param name="Applied">Every migration now recorded as applied.</param>
    /// <param name="AppliedNow">How many of those this call applied.</param>
    /// <param name="StoppedBefore">The held migration the call stopped in front of, or null when nothing is pending.</param>
    internal sealed record SectionMigrationResult(
        IReadOnlyList<string> Applied, int AppliedNow, string? StoppedBefore);

    /// <summary>
    /// Brings one section context up to date, choosing between the three baseline branches
    /// described on the class, and applies whatever migrations remain after that decision.
    /// </summary>
    /// <param name="db">The section context to migrate.</param>
    /// <param name="sentinelTable">The section’s baseline-presence table.</param>
    /// <param name="logger">Records migration decisions and failures.</param>
    /// <param name="ct">Cancels migration work.</param>
    /// <param name="beforeSchemaChange">
    /// Invoked immediately before anything writes to the schema, including the bookkeeping that creates the history
    /// table. Idempotent across contexts: one snapshot per boot.
    /// </param>
    /// <param name="held">
    /// Migrations to stop in front of: the first pending one found here, and every pending migration after it, stay
    /// unapplied. Nothing already applied is undone, wherever it sits in the chain.
    /// </param>
    public static async Task<SectionMigrationResult> MigrateAsync(
        DbContext db,
        string sentinelTable,
        ILogger logger,
        Func<CancellationToken, Task> beforeSchemaChange,
        CancellationToken ct,
        IReadOnlySet<string>? held = null)
    {
        var contextName = db.GetType().Name;
        try
        {
            var historyTable = SectionMigrationsHistory.TableFor(db.GetType());
            var historyTableExists = await TableExistsAsync(db, historyTable, ct);

            // EF's applied/pending reads SELECT from the history table and log an Error when it doesn't exist yet,
            // which reads like an outage on a new section's first boot. The information_schema probe above asks
            // without that failing SELECT, so skip the EF reads when it says no.
            var applied = historyTableExists
                ? (await db.Database.GetAppliedMigrationsAsync(ct)).ToList()
                : [];

            if (applied.Count == 0 && await TableExistsAsync(db, sentinelTable, ct))
            {
                var baselineId = db.Database.GetMigrations().First();
                logger.LogWarning(
                    "{Context}: tables exist but history is empty - recording baseline {Baseline} as applied without executing",
                    contextName, baselineId);
                await beforeSchemaChange(ct);
                await RecordBaselineAsAppliedAsync(db, baselineId, ct);
                applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
                historyTableExists = true;
            }

            var pending = historyTableExists
                ? (await db.Database.GetPendingMigrationsAsync(ct)).ToList()
                : db.Database.GetMigrations().ToList();

            // Warning level so the per-boot migration breadcrumb survives production's default log filtering.
            logger.LogWarning(
                "{Context}: {AppliedCount} applied migrations, {PendingCount} pending",
                contextName, applied.Count, pending.Count);

            var stoppedBefore = held is null ? null : pending.FirstOrDefault(held.Contains);
            var toApply = pending
                .TakeWhile(migration => !string.Equals(migration, stoppedBefore, StringComparison.Ordinal))
                .ToList();
            if (stoppedBefore is not null)
            {
                logger.LogWarning("{Context}: stopping before migration: {Migration}", contextName, stoppedBefore);
            }

            if (toApply.Count > 0)
            {
                ThrowOnPendingModelChanges(db);
                await beforeSchemaChange(ct);
                if (!historyTableExists)
                {
                    await CreateHistoryTableIfNotExistsAsync(db, ct);
                }

                foreach (var migration in toApply)
                {
                    logger.LogWarning("{Context}: applying pending migration: {Migration}", contextName, migration);
                    await ApplyAsync(db, migration, ct);
                }

                logger.LogWarning(
                    "{Context}: migrations complete - {AppliedCount} total applied",
                    contextName, applied.Count + toApply.Count);
            }

            return new SectionMigrationResult([.. applied, .. toApply], toApply.Count, stoppedBefore);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Section migration failed for {Context}. The application may not function correctly",
                contextName);
            throw;
        }
    }

    /// <summary>
    /// Runs one migration and records it, in one transaction under EF's migration lock, with the same commands EF's own
    /// <c>MigrateAsync</c> would run for it. The history table must exist.
    /// </summary>
    internal static async Task ApplyAsync(DbContext db, string migrationId, CancellationToken ct)
    {
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations[migrationId], db.Database.ProviderName!);
        var commands = db.GetService<IMigrationsSqlGenerator>().Generate(
            migration.UpOperations, db.GetService<IModelRuntimeInitializer>().Initialize(migration.TargetModel));
        var history = db.GetService<IHistoryRepository>();
        var recordApplied = history.GetInsertScript(new HistoryRow(migrationId, ProductInfo.GetVersion()));
        var executor = db.GetService<IMigrationCommandExecutor>();
        var connection = db.GetService<IRelationalConnection>();

        if (commands.Any(command => command.TransactionSuppressed))
        {
            // A command that cannot run in a transaction: EF's executor commits around it, and the history row
            // follows by itself, as in EF's own path.
            await executor.ExecuteNonQueryAsync(commands, connection, ct);
            await db.Database.ExecuteSqlRawAsync(recordApplied, ct);
        }
        else
        {
            var transaction = await db.Database.BeginTransactionAsync(ct);
            await using (transaction.ConfigureAwait(false))
            {
                using (await history.AcquireDatabaseLockAsync(ct))
                {
                    await executor.ExecuteNonQueryAsync(commands, connection, ct);
                    await db.Database.ExecuteSqlRawAsync(recordApplied, ct);
                }

                await transaction.CommitAsync(ct);
            }
        }

        // As Npgsql's own migrator does: a new extension, enum or range type is unknown to open connections until reload.
        var addsTypes = migration.UpOperations.OfType<AlterDatabaseOperation>().Any(operation =>
            operation.GetPostgresExtensions().Count > 0
            || operation.GetPostgresEnums().Count > 0
            || operation.GetPostgresRanges().Count > 0);
        if (addsTypes)
        {
            await db.Database.OpenConnectionAsync(ct);
            try
            {
                await ((NpgsqlConnection)db.Database.GetDbConnection()).ReloadTypesAsync(ct);
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }

    /// <summary>
    /// The check EF's own <c>MigrateAsync</c> makes: a model that has moved on from its snapshot means a migration was
    /// never generated, and applying the rest would leave the tables behind the code.
    /// </summary>
    private static void ThrowOnPendingModelChanges(DbContext db)
    {
        if (db.GetService<IMigrationsAssembly>().ModelSnapshot is not null && db.Database.HasPendingModelChanges())
        {
            throw new InvalidOperationException(
                $"{db.GetType().Name} has model changes with no migration. Add one with 'dotnet ef migrations add'.");
        }
    }

    /// <summary>
    /// Whether <paramref name="tableName"/> exists in the <c>public</c> schema: an information_schema probe, never the
    /// EF history read, which logs an Error when the table is missing.
    /// </summary>
    internal static async Task<bool> TableExistsAsync(DbContext db, string tableName, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var connection = db.Database.GetDbConnection();
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                // Plain string comparison, not to_regclass: to_regclass parses its
                // argument as an identifier and lowercases unquoted names, so a
                // mixed-case table name like DataProtectionKeys would never match.
                command.CommandText =
                    "SELECT EXISTS (SELECT 1 FROM information_schema.tables " +
                    "WHERE table_schema = 'public' AND table_name = @table)";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@table";
                parameter.Value = tableName;
                command.Parameters.Add(parameter);
                var result = await command.ExecuteScalarAsync(ct);
                return result is true;
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task RecordBaselineAsAppliedAsync(DbContext db, string baselineId, CancellationToken ct)
    {
        await CreateHistoryTableIfNotExistsAsync(db, ct);
        await db.Database.ExecuteSqlRawAsync(
            db.GetService<IHistoryRepository>().GetInsertScript(new HistoryRow(baselineId, ProductInfo.GetVersion())), ct);
    }

    private static Task CreateHistoryTableIfNotExistsAsync(DbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(db.GetService<IHistoryRepository>().GetCreateIfNotExistsScript(), ct);
}
