using Humans.Audit.Contracts;
using Humans.Base.Data;
using Humans.Base.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Humans.Base.Hosting;

/// <summary>
/// Applies pending EF migrations in <c>StartingAsync</c>, before cache warmup and other hosted services read tables
/// that may not exist yet, running each context through <see cref="SectionMigrationRunner"/> in registration order.
/// A <see cref="PreMigrationSnapshot"/> is taken immediately before the boot's first change, so no deploy can change
/// the database without leaving a recoverable point behind.
/// </summary>
/// <remarks>
/// A retired <see cref="SqlCopy"/> runs here too, between the migrations it names: a section stops in front of the
/// drop a copy has to run before, the copy runs, and the section goes on. Once the database has changed, any failure
/// is a <see cref="StartupHaltException"/>: the app must not run on a half-updated database.
/// </remarks>
internal sealed class DatabaseMigrationHostedService(
    IServiceScopeFactory scopeFactory,
    ILoggerFactory loggerFactory,
    IEnumerable<SectionDbContextRegistration> sectionContexts,
    IEnumerable<ISectionSqlCopies> sqlCopies,
    IConfiguration configuration,
    IHostEnvironment environment)
    : IHostedLifecycleService
{
    private readonly ILogger _logger = loggerFactory.CreateLogger("DatabaseMigration");

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var sectionContextInstances = sectionContexts
            .Select(section => (
                section, Context: (DbContext)scope.ServiceProvider.GetRequiredService(section.ContextType)))
            .ToList();
        var copies = sqlCopies
            .SelectMany(contribution => contribution.SqlCopies())
            .Where(copy => copy.Retired)
            .OrderBy(copy => copy.Key, StringComparer.Ordinal)
            .ToList();
        var snapshot = CreateSnapshot();

        Func<CancellationToken, Task> beforeChange;
        if (snapshot is null)
        {
            beforeChange = static _ => Task.CompletedTask;
        }
        else
        {
            // Collected once, before any context applies anything, so the marker records the frontier the whole deploy
            // must clear, not just the context that happens to trigger the dump.
            var contexts = sectionContextInstances.Select(instance => instance.Context).ToList();
            var pendingFrontier = await CollectPendingFrontierAsync(contexts, cancellationToken);
            pendingFrontier.AddRange(await CollectPendingCopiesAsync(contexts, copies, cancellationToken));
            beforeChange = ct => snapshot.EnsureCapturedAsync(pendingFrontier, ct);
        }

        await RunChainsAsync(
            sectionContextInstances, copies, _logger, beforeChange,
            scope.ServiceProvider.GetRequiredService<IAuditLogService>, cancellationToken);

        // Reached only if every context migrated and every copy ran, so this is what tells the next boot that the
        // snapshot above is history rather than the rollback point for an unfinished deploy.
        snapshot?.MarkMigrationsComplete();
    }

    /// <summary>
    /// Brings every section up to date around the copies: sections advance in order, each stopping in front of a
    /// drop a waiting copy names as its <see cref="SqlCopy.Before"/>; every copy whose <see cref="SqlCopy.After"/>
    /// migrations are in then runs; repeat until nothing is left. A round that moves nothing halts.
    /// </summary>
    /// <param name="sections">The section contexts, in the order they migrate.</param>
    /// <param name="copies">The retired copies, in the order they run when several are ready.</param>
    /// <param name="logger">Records what was applied, held and copied.</param>
    /// <param name="beforeChange">Invoked before anything changes the database. One snapshot per boot.</param>
    /// <param name="audit">Resolved only once a copy changed rows: the Audit tables must be up to date by then.</param>
    /// <param name="ct">Cancels the update.</param>
    internal static async Task RunChainsAsync(
        IReadOnlyList<(SectionDbContextRegistration Section, DbContext Context)> sections,
        IReadOnlyList<SqlCopy> copies,
        ILogger logger,
        Func<CancellationToken, Task> beforeChange,
        Func<IAuditLogService> audit,
        CancellationToken ct)
    {
        var applied = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var unfinished = sections.ToList();
        var waiting = copies.ToList();
        var changed = false;

        // A section that fails on its second migration never reports its first, so the hook is the only early signal.
        async Task BeforeChangeAsync(CancellationToken token)
        {
            await beforeChange(token);
            changed = true;
        }

        bool IsApplied(MigrationStep step) =>
            applied.TryGetValue(step.Section, out var ids) && ids.Contains(step.Migration, StringComparer.Ordinal);

        try
        {
            while (unfinished.Count > 0 || waiting.Count > 0)
            {
                var moved = false;

                foreach (var (section, context) in unfinished.ToList())
                {
                    var name = SectionMigrationsHistory.NameFor(context.GetType());
                    var held = waiting
                        .Where(copy => string.Equals(copy.Before?.Section, name, StringComparison.Ordinal))
                        .Select(copy => copy.Before!.Migration)
                        .ToHashSet(StringComparer.Ordinal);
                    var result = await SectionMigrationRunner.MigrateAsync(
                        context, section.SentinelTable, logger, BeforeChangeAsync, ct, held);

                    applied[name] = result.Applied;
                    if (result.AppliedNow > 0)
                    {
                        moved = changed = true;
                    }

                    if (result.StoppedBefore is null)
                    {
                        unfinished.Remove((section, context));
                    }
                }

                foreach (var copy in waiting.ToList())
                {
                    // The drop is in: what the copy reads is gone, so it never runs again.
                    var dropped = copy.Before is { } before && IsApplied(before);
                    if (!dropped)
                    {
                        if (!copy.After.All(IsApplied)
                            || waiting.Any(other => string.Equals(other.Key, copy.AfterCopy, StringComparison.Ordinal)))
                        {
                            continue;
                        }

                        changed |= await RunCopyAsync(sections[0].Context, copy, logger, BeforeChangeAsync, audit, ct);
                    }

                    waiting.Remove(copy);
                    moved = true;
                }

                if (!moved && (unfinished.Count > 0 || waiting.Count > 0))
                {
                    throw new StartupHaltException(DescribeStuck(waiting, IsApplied));
                }
            }
        }
        catch (Exception ex) when (changed && ex is not StartupHaltException)
        {
            throw new StartupHaltException(
                $"Updating the database failed part-way, and some changes may have been made: {ex.Message}", ex);
        }
    }

    /// <summary>Runs one ready copy if it has rows to move, and writes its audit entries. True when it changed rows.</summary>
    private static async Task<bool> RunCopyAsync(
        DbContext db,
        SqlCopy copy,
        ILogger logger,
        Func<CancellationToken, Task> beforeChange,
        Func<IAuditLogService> audit,
        CancellationToken ct)
    {
        bool pending;
        try
        {
            pending = await SqlCopyRunner.HasPendingAsync(db, copy, ct);
        }
        catch (Exception ex)
        {
            throw new StartupHaltException(
                $"The data copy {copy.Key} could not read what it has left to move: {ex.Message}", ex);
        }

        if (!pending)
        {
            return false;
        }

        await beforeChange(ct);

        IReadOnlyList<SqlCopyChange> changes;
        try
        {
            changes = await SqlCopyRunner.RunAsync(db, copy, ct);
        }
        catch (Exception ex)
        {
            throw new StartupHaltException($"The data copy {copy.Key} failed and changed nothing: {ex.Message}", ex);
        }

        // Warning level, like the migration breadcrumbs: on our own deployments the button ran first, so rows moved
        // here mean a database we believed done was not.
        logger.LogWarning("Data copy {Key} ran at start-up: {Rows} row(s) changed", copy.Key, changes.Count);
        try
        {
            foreach (var change in changes)
            {
                await audit().LogAsync(
                    change.Action, change.SubjectType, change.SubjectId, change.Description, jobName: copy.Key,
                    change.TargetId, change.TargetType);
            }
        }
        catch (Exception ex)
        {
            throw new StartupHaltException(
                $"The data copy {copy.Key} moved its rows, but its audit entries could not be written: {ex.Message}", ex);
        }

        return true;
    }

    /// <summary>What each waiting copy is waiting for, for the halt page.</summary>
    private static string DescribeStuck(IReadOnlyList<SqlCopy> waiting, Func<MigrationStep, bool> isApplied)
    {
        var reasons = waiting.Select(copy =>
            copy.After.FirstOrDefault(step => !isApplied(step)) is { } missing
                ? $"The data copy {copy.Key} waits for migration {missing.Migration} in {missing.Section}, which cannot be applied yet."
                : $"The data copy {copy.Key} waits for the data copy {copy.AfterCopy}.");
        return "Updating the database is stuck. " + string.Join(" ", reasons);
    }

    /// <summary>
    /// The copies that may still have work, as <c>copy:key</c> frontier entries: one that cannot be judged yet because
    /// its tables are not all there, and one that has rows to move. A dry read.
    /// </summary>
    internal static async Task<List<string>> CollectPendingCopiesAsync(
        IReadOnlyList<DbContext> sectionContexts, IReadOnlyList<SqlCopy> copies, CancellationToken cancellationToken)
    {
        var pending = new List<string>();
        if (copies.Count == 0)
        {
            return pending;
        }

        var applied = new HashSet<MigrationStep>();
        foreach (var context in sectionContexts)
        {
            var historyTable = SectionMigrationsHistory.TableFor(context.GetType());
            if (await SectionMigrationRunner.TableExistsAsync(context, historyTable, cancellationToken))
            {
                var name = SectionMigrationsHistory.NameFor(context.GetType());
                applied.UnionWith((await context.Database.GetAppliedMigrationsAsync(cancellationToken))
                    .Select(migration => new MigrationStep(name, migration)));
            }
        }

        foreach (var copy in copies)
        {
            if (copy.Before is { } before && applied.Contains(before))
            {
                continue;
            }

            if (!copy.After.All(applied.Contains)
                || await SqlCopyRunner.HasPendingAsync(sectionContexts[0], copy, cancellationToken))
            {
                pending.Add($"copy:{copy.Key}");
            }
        }

        return pending;
    }

    /// <summary>
    /// Every migration pending across every section context, qualified by context type so identically-timestamped IDs
    /// from different contexts never collide. A dry read: nothing here applies anything.
    /// </summary>
    internal static async Task<List<string>> CollectPendingFrontierAsync(
        IEnumerable<DbContext> sectionContexts, CancellationToken cancellationToken)
    {
        var frontier = new List<string>();
        foreach (var context in sectionContexts)
        {
            var contextName = context.GetType().Name;

            // GetPendingMigrationsAsync logs an Error when the history table doesn't exist yet (a new section's first
            // boot); then every migration the context knows is pending by definition, so skip the read.
            var historyTable = SectionMigrationsHistory.TableFor(context.GetType());
            var pending = await SectionMigrationRunner.TableExistsAsync(context, historyTable, cancellationToken)
                ? await context.Database.GetPendingMigrationsAsync(cancellationToken)
                : context.Database.GetMigrations();
            frontier.AddRange(pending.Select(migration => $"{contextName}:{migration}"));
        }

        return frontier;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Builds the snapshot this boot dumps through, or <see langword="null"/> where snapshots do
    /// not apply. Only the deployed environments snapshot: Development and the integration-test
    /// host ("Testing") run against disposable local databases and have no <c>pg_dump</c>
    /// alongside them, so there is nothing to protect and nothing to dump with.
    /// </summary>
    private PreMigrationSnapshot? CreateSnapshot()
    {
        if (!environment.IsProduction() && !environment.IsStaging())
        {
            _logger.LogDebug(
                "Pre-migration snapshot disabled: environment is {Environment}",
                environment.EnvironmentName);
            return null;
        }

        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

        return new PreMigrationSnapshot(connectionString, _logger);
    }

}
