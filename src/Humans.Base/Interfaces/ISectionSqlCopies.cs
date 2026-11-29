using Humans.Audit.Contracts;
using Humans.Base.Hosting;

namespace Humans.Base.Interfaces;

/// <summary>
/// The SQL copies a section owns: data moves into the section's own tables that plain SQL can express, so the same
/// statements run from the Apply button on our deployments and by themselves at start-up on every other one.
/// </summary>
/// <remarks>
/// Registered by the section that owns the new place. Design:
/// <c>docs/superpowers/specs/2026-11-29-data-migrations-for-other-deployments-design.md</c>.
/// </remarks>
public interface ISectionSqlCopies : ISectionContribution
{
    /// <summary>The section's registered copies.</summary>
    IEnumerable<SqlCopy> SqlCopies();
}

/// <summary>One registered SQL copy.</summary>
/// <param name="Key">Stable, published id, section-first: <c>camps.registration-info-from-city-planning</c>.</param>
/// <param name="Section">The owning section's name.</param>
/// <param name="Title">What the copy does, for the operator.</param>
/// <param name="Retires">What the retirement PR deletes once the copy reports done.</param>
/// <param name="PendingSql">
/// One query returning a row per row still to move, with the columns the operator should see. No rows means nothing
/// to do.
/// </param>
/// <param name="Statements">
/// The copy, in order, run in one transaction. No parameters: time and new ids come from the database. Each changes
/// nothing for rows already moved, and returns one row per change with the columns <c>action</c>,
/// <c>subject_type</c>, <c>subject_id</c> and <c>description</c>, and optionally <c>target_type</c> and
/// <c>target_id</c>, which become its audit entries.
/// </param>
/// <param name="Tables">
/// Every table the pending query and the statements read or write. The build fails when a later migration drops,
/// renames or rewrites one of them without the copy being moved along with it.
/// </param>
/// <param name="Actions">Every audit action the statements return, matched on <c>action</c> by name.</param>
/// <param name="After">For each section the statements read or write, the migration that must be applied first.</param>
public sealed record SqlCopy(
    string Key,
    string Section,
    string Title,
    string Retires,
    string PendingSql,
    IReadOnlyList<string> Statements,
    IReadOnlyList<string> Tables,
    IReadOnlyList<AuditActionDefinition> Actions,
    IReadOnlyList<MigrationStep> After)
{
    /// <summary>
    /// The migration that removes what the copy reads. Start-up holds it until the copy has run, and once it is
    /// applied the copy never runs again.
    /// </summary>
    public MigrationStep? Before { get; init; }

    /// <summary>The key of a copy that must run first.</summary>
    public string? AfterCopy { get; init; }

    /// <summary>
    /// False while the copy is on the data migrations page and only the button runs it. True once its retirement PR
    /// has merged: from then on start-up runs it.
    /// </summary>
    public bool Retired { get; init; }

    /// <summary>
    /// Runs after a button press, for the section to reload what it caches: the statements do not go through its
    /// services. Not run at start-up, where nothing is cached yet.
    /// </summary>
    public Func<IServiceProvider, CancellationToken, Task>? Reload { get; init; }

    /// <summary>
    /// The copy as an entry on the data migrations page: its pending rows, and an Apply that runs the statements for
    /// the acting admin, writes one audit entry per changed row and calls <see cref="Reload"/>.
    /// </summary>
    public DataMigration AsDataMigration() => new(
        Key, Section, Title, Retires,
        (services, ct) => SqlCopyRunner.ReadPendingAsync(services, this, ct),
        (services, actorUserId, ct) => SqlCopyRunner.ApplyAsync(services, this, actorUserId, ct));
}

/// <summary>One migration in one section's chain.</summary>
/// <param name="Section">The section's migration name, <c>Teams</c> for <c>TeamsDbContext</c>.</param>
/// <param name="Migration">The migration id, <c>20261120101500_DropGovernanceTeams</c>.</param>
public sealed record MigrationStep(string Section, string Migration);
