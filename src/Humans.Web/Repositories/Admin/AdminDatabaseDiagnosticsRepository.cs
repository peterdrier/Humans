using Humans.Base.Data;
using Humans.Base.Interfaces.Admin;
using Humans.Web.Data;
using Humans.Base.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Humans.Web.Repositories.Admin;

internal sealed class AdminDatabaseDiagnosticsRepository(
    IDbContextFactory<SystemDbContext> factory,
    IServiceScopeFactory scopeFactory,
    IEnumerable<SectionDbContextRegistration> sectionContexts)
    : SectionRepository<SystemDbContext>(factory), IAdminDatabaseDiagnosticsRepository
{
    public async Task<DatabaseMigrationStatus> GetMigrationStatusAsync(CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
        var pending = await db.Database.GetPendingMigrationsAsync(ct);

        // Section contexts are scoped, so resolve them through a scope, as DatabaseMigrationHostedService does.
        // The top-level fields report SystemDbContext.
        var sections = new List<SectionMigrationStatus>();
        using var scope = scopeFactory.CreateScope();
        foreach (var section in sectionContexts)
        {
            var sectionDb = (DbContext)scope.ServiceProvider.GetRequiredService(section.ContextType);
            var sectionApplied = (await sectionDb.Database.GetAppliedMigrationsAsync(ct)).ToList();
            var sectionPending = await sectionDb.Database.GetPendingMigrationsAsync(ct);
            sections.Add(new SectionMigrationStatus(
                Context: section.ContextType.Name,
                LastApplied: sectionApplied.LastOrDefault(),
                AppliedCount: sectionApplied.Count,
                PendingCount: sectionPending.Count()));
        }

        return new DatabaseMigrationStatus(
            LastApplied: applied.LastOrDefault(),
            AppliedCount: applied.Count,
            PendingCount: pending.Count(),
            Applied: applied,
            Sections: sections);
    }

    public async Task<DatabaseInfo> GetDatabaseInfoAsync(CancellationToken ct = default)
    {
        await using var db = await CreateDbContextAsync(ct);

        var summary = (await db.Database.SqlQueryRaw<DatabaseServerSummary>(SummarySql).ToListAsync(ct)).Single();
        var tables = await db.Database.SqlQueryRaw<DatabaseTableInfo>(TablesSql).ToListAsync(ct);
        var indexes = await db.Database.SqlQueryRaw<DatabaseIndexInfo>(IndexesSql).ToListAsync(ct);
        var connections = await db.Database.SqlQueryRaw<DatabaseConnectionInfo>(ConnectionsSql).ToListAsync(ct);
        var settings = await db.Database.SqlQueryRaw<DatabaseSettingInfo>(SettingsSql).ToListAsync(ct);
        var extensions = await db.Database.SqlQueryRaw<DatabaseExtensionInfo>(ExtensionsSql).ToListAsync(ct);

        return new DatabaseInfo(summary, tables, indexes, connections, settings, extensions);
    }

    private const string SummarySql = """
        SELECT current_setting('server_version') AS "ServerVersion",
               version() AS "FullVersion",
               current_database()::text AS "DatabaseName",
               pg_size_pretty(pg_database_size(current_database())) AS "DatabaseSize",
               pg_postmaster_start_time() AS "ServerStartedAt",
               d.stats_reset AS "StatsResetAt",
               (SELECT count(*)::int FROM pg_stat_activity a WHERE a.datname = current_database()) AS "Connections",
               current_setting('max_connections')::int AS "MaxConnections",
               round(100.0 * d.blks_hit / nullif(d.blks_hit + d.blks_read, 0), 2)::float8 AS "CacheHitPercent",
               d.xact_commit AS "Commits",
               d.xact_rollback AS "Rollbacks",
               d.deadlocks AS "Deadlocks",
               d.temp_files AS "TempFiles",
               d.temp_bytes AS "TempBytes"
        FROM pg_stat_database d
        WHERE d.datname = current_database()
        """;

    // Catalog and stats views only: an exact count(*) would read every section's tables from the Shell.
    private const string TablesSql = """
        SELECT n.nspname::text AS "Schema",
               c.relname::text AS "Name",
               coalesce(s.n_live_tup, 0) AS "Rows",
               pg_total_relation_size(c.oid) AS "TotalBytes",
               pg_relation_size(c.oid) AS "TableBytes",
               pg_indexes_size(c.oid) AS "IndexBytes",
               coalesce(s.n_dead_tup, 0) AS "DeadRows",
               coalesce(s.seq_scan, 0) AS "SeqScans",
               coalesce(s.idx_scan, 0) AS "IndexScans",
               coalesce(s.n_tup_ins, 0) AS "Inserts",
               coalesce(s.n_tup_upd, 0) AS "Updates",
               coalesce(s.n_tup_del, 0) AS "Deletes",
               greatest(s.last_vacuum, s.last_autovacuum) AS "LastVacuum",
               greatest(s.last_analyze, s.last_autoanalyze) AS "LastAnalyze"
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        LEFT JOIN pg_stat_user_tables s ON s.relid = c.oid
        WHERE c.relkind = 'r'
          AND n.nspname NOT IN ('pg_catalog', 'information_schema')
          AND n.nspname NOT LIKE 'pg_toast%'
          AND c.relpersistence <> 't'
        ORDER BY pg_total_relation_size(c.oid) DESC
        """;

    private const string IndexesSql = """
        SELECT s.schemaname::text AS "Schema",
               s.relname::text AS "Table",
               s.indexrelname::text AS "Name",
               pg_relation_size(s.indexrelid) AS "Bytes",
               s.idx_scan AS "Scans",
               i.indisunique AS "IsUnique",
               i.indisprimary AS "IsPrimary"
        FROM pg_stat_user_indexes s
        JOIN pg_index i ON i.indexrelid = s.indexrelid
        ORDER BY pg_relation_size(s.indexrelid) DESC
        """;

    private const string ConnectionsSql = """
        SELECT pid AS "Pid",
               nullif(application_name, '') AS "Application",
               usename::text AS "User",
               client_addr::text AS "ClientAddress",
               state AS "State",
               CASE WHEN wait_event IS NULL THEN NULL ELSE wait_event_type || ': ' || wait_event END AS "WaitEvent",
               backend_start AS "BackendStart",
               query_start AS "QueryStart",
               left(query, 500) AS "Query"
        FROM pg_stat_activity
        WHERE datname = current_database()
        ORDER BY backend_start
        """;

    // Everything changed from its built-in default, plus the handful worth seeing even when untouched.
    private const string SettingsSql = """
        SELECT name AS "Name",
               current_setting(name) AS "Value",
               source AS "Source",
               category AS "Category"
        FROM pg_settings
        WHERE source NOT IN ('default', 'override')
           OR name IN ('shared_buffers', 'work_mem', 'maintenance_work_mem', 'effective_cache_size',
                       'max_connections', 'TimeZone', 'server_encoding', 'lc_collate', 'autovacuum')
        ORDER BY category, name
        """;

    private const string ExtensionsSql = """
        SELECT e.extname::text AS "Name",
               e.extversion AS "Version",
               n.nspname::text AS "Schema"
        FROM pg_extension e
        JOIN pg_namespace n ON n.oid = e.extnamespace
        ORDER BY e.extname
        """;
}
