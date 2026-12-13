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
/// A retired <see cref="Handover"/> runs here too, between the migrations it names: a section stops in front of the
/// drop a handover has to run before, the handover runs, and the section goes on. Once the database has changed, any failure
/// is a <see cref="StartupHaltException"/>: the app must not run on a half-updated database.
/// </remarks>
internal sealed class DatabaseMigrationHostedService(
    IServiceScopeFactory scopeFactory,
    ILoggerFactory loggerFactory,
    IEnumerable<SectionDbContextRegistration> sectionContexts,
    IEnumerable<ISectionHandovers> handoverSections,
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
        var handovers = handoverSections
            .SelectMany(contribution => contribution.Handovers())
            .Where(handover => handover.Retired)
            .OrderBy(handover => handover.Key, StringComparer.Ordinal)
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
            pendingFrontier.AddRange(await CollectPendingHandoversAsync(contexts, handovers, cancellationToken));
            beforeChange = ct => snapshot.EnsureCapturedAsync(pendingFrontier, ct);
        }

        await RunChainsAsync(
            sectionContextInstances, handovers, _logger, beforeChange,
            scope.ServiceProvider.GetRequiredService<IAuditLogService>, cancellationToken);

        // Reached only if every context migrated and every handover ran, so this is what tells the next boot that the
        // snapshot above is history rather than the rollback point for an unfinished deploy.
        snapshot?.MarkMigrationsComplete();
    }

    /// <summary>
    /// Brings every section up to date around the handovers: sections advance in order, each stopping in front of a
    /// drop a waiting handover names as its <see cref="Handover.Before"/>; every handover whose <see cref="Handover.After"/>
    /// migrations are in then runs; repeat until nothing is left. A round that moves nothing halts.
    /// </summary>
    /// <param name="sections">The section contexts, in the order they migrate.</param>
    /// <param name="handovers">The retired handovers, in the order they run when several are ready.</param>
    /// <param name="logger">Records what was applied, held and handed over.</param>
    /// <param name="beforeChange">Invoked before anything changes the database. One snapshot per boot.</param>
    /// <param name="audit">Resolved only once a handover changed rows: the Audit tables must be up to date by then.</param>
    /// <param name="ct">Cancels the update.</param>
    internal static async Task RunChainsAsync(
        IReadOnlyList<(SectionDbContextRegistration Section, DbContext Context)> sections,
        IReadOnlyList<Handover> handovers,
        ILogger logger,
        Func<CancellationToken, Task> beforeChange,
        Func<IAuditLogService> audit,
        CancellationToken ct)
    {
        var applied = new HashSet<MigrationStep>();
        var unfinished = sections.ToList();
        var waiting = handovers.ToList();
        var changed = false;

        // A section that fails on its second migration never reports its first, so the hook is the only signal.
        async Task BeforeChangeAsync(CancellationToken token)
        {
            await beforeChange(token);
            changed = true;
        }

        try
        {
            int left;
            do
            {
                foreach (var (section, context) in unfinished.ToList())
                {
                    var name = SectionMigrationsHistory.NameFor(context.GetType());
                    var held = waiting
                        .Where(handover => string.Equals(handover.Before?.Section, name, StringComparison.Ordinal))
                        .Select(handover => handover.Before!.Migration)
                        .ToHashSet(StringComparer.Ordinal);
                    var result = await SectionMigrationRunner.MigrateAsync(
                        context, section.SentinelTable, logger, BeforeChangeAsync, ct, held);

                    applied.UnionWith(result.Applied.Select(migration => new MigrationStep(name, migration)));
                    if (!result.Stopped)
                    {
                        unfinished.Remove((section, context));
                    }
                }

                left = waiting.Count;
                foreach (var handover in waiting.ToList())
                {
                    // The drop is in: what the handover reads is gone, so it never runs again.
                    var dropped = handover.Before is { } before && applied.Contains(before);
                    if (!dropped)
                    {
                        if (!handover.After.All(applied.Contains)
                            || waiting.Any(other => string.Equals(other.Key, handover.AfterHandover, StringComparison.Ordinal)))
                        {
                            continue;
                        }

                        await RunHandoverAsync(sections[0].Context, handover, logger, BeforeChangeAsync, audit, ct);
                    }

                    waiting.Remove(handover);
                }

                // A section only stops for a waiting handover, so a round that finishes no handover can never move again.
                if (left > 0 && waiting.Count == left)
                {
                    throw new StartupHaltException(DescribeStuck(waiting, applied));
                }
            }
            while (waiting.Count < left);
        }
        catch (Exception ex) when (changed && ex is not StartupHaltException)
        {
            throw new StartupHaltException(
                $"Updating the database failed part-way, and some changes may have been made: {ex.Message}", ex);
        }
    }

    /// <summary>Runs one ready handover if it has rows to move, and writes its audit entries.</summary>
    private static async Task RunHandoverAsync(
        DbContext db,
        Handover handover,
        ILogger logger,
        Func<CancellationToken, Task> beforeChange,
        Func<IAuditLogService> audit,
        CancellationToken ct)
    {
        bool pending;
        try
        {
            pending = await HandoverRunner.HasPendingAsync(db, handover, ct);
        }
        catch (Exception ex)
        {
            throw new StartupHaltException(
                $"The handover {handover.Key} could not read what it has left to move: {ex.Message}", ex);
        }

        if (!pending)
        {
            return;
        }

        await beforeChange(ct);

        IReadOnlyList<HandoverChange> changes;
        try
        {
            changes = await HandoverRunner.RunAsync(db, handover, ct);
        }
        catch (Exception ex)
        {
            throw new StartupHaltException($"The handover {handover.Key} failed and changed nothing: {ex.Message}", ex);
        }

        // Warning level, like the migration breadcrumbs: on our own deployments the button ran first, so rows moved
        // here mean a database we believed done was not.
        logger.LogWarning("Handover {Key} ran at start-up: {Rows} row(s) changed", handover.Key, changes.Count);
        foreach (var change in changes)
        {
            await audit().LogAsync(
                change.Action, change.SubjectType, change.SubjectId, change.Description, jobName: handover.Key,
                change.TargetId, change.TargetType);
        }
    }

    /// <summary>What each waiting handover is waiting for, for the halt page.</summary>
    private static string DescribeStuck(IReadOnlyList<Handover> waiting, HashSet<MigrationStep> applied)
    {
        var reasons = waiting.Select(handover =>
            handover.After.FirstOrDefault(step => !applied.Contains(step)) is { } missing
                ? $"The handover {handover.Key} waits for migration {missing.Migration} in {missing.Section}, which cannot be applied yet."
                : $"The handover {handover.Key} waits for the handover {handover.AfterHandover}.");
        return "Updating the database is stuck. " + string.Join(' ', reasons);
    }

    /// <summary>
    /// The handovers that may still have work, as <c>handover:key</c> frontier entries: one that cannot be judged yet because
    /// its tables are not all there, and one that has rows to move. A dry read.
    /// </summary>
    internal static async Task<List<string>> CollectPendingHandoversAsync(
        IReadOnlyList<DbContext> sectionContexts, IReadOnlyList<Handover> handovers, CancellationToken cancellationToken)
    {
        var pending = new List<string>();
        if (handovers.Count == 0)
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

        foreach (var handover in handovers)
        {
            if (handover.Before is { } before && applied.Contains(before))
            {
                continue;
            }

            if (!handover.After.All(applied.Contains)
                || await HandoverRunner.HasPendingAsync(sectionContexts[0], handover, cancellationToken))
            {
                pending.Add($"handover:{handover.Key}");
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
