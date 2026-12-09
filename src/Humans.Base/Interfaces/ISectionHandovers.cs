using Humans.Audit.Contracts;
using Humans.Base.Hosting;

namespace Humans.Base.Interfaces;

/// <summary>
/// The handovers a section owns: data moves into the section's own tables that plain SQL can express, so the same
/// statements run from the Apply button on our deployments and by themselves at start-up on every other one.
/// </summary>
/// <remarks>
/// Registered by the section that owns the new place. Design:
/// <c>docs/superpowers/specs/2026-11-29-data-migrations-for-other-deployments-design.md</c>.
/// </remarks>
public interface ISectionHandovers : ISectionContribution
{
    /// <summary>The section's registered handovers.</summary>
    IEnumerable<Handover> Handovers();
}

/// <summary>One registered handover.</summary>
/// <param name="Key">Stable, published id, section-first: <c>camps.registration-info-from-city-planning</c>.</param>
/// <param name="Section">The owning section's name.</param>
/// <param name="Title">What the handover does, for the operator.</param>
/// <param name="Retires">What the retirement PR deletes once the handover reports done.</param>
/// <param name="PendingSql">
/// One query returning a row per row still to move, with the columns the operator should see. No rows means nothing
/// to do.
/// </param>
/// <param name="Statements">
/// The handover, in order, run in one transaction. No parameters: time and new ids come from the database. Each changes
/// nothing for rows already moved, and returns one row per change with the columns <c>action</c>,
/// <c>subject_type</c>, <c>subject_id</c> and <c>description</c>, and optionally <c>target_type</c> and
/// <c>target_id</c>, which become its audit entries.
/// </param>
/// <param name="Actions">Every audit action the statements return, matched on <c>action</c> by name.</param>
/// <param name="After">For each section the statements read or write, the migration that must be applied first.</param>
public sealed record Handover(
    string Key,
    string Section,
    string Title,
    string Retires,
    string PendingSql,
    IReadOnlyList<string> Statements,
    IReadOnlyList<AuditActionDefinition> Actions,
    IReadOnlyList<MigrationStep> After)
{
    /// <summary>
    /// The migration that removes what the handover reads. Start-up holds it until the handover has run, and once it is
    /// applied the handover never runs again.
    /// </summary>
    public MigrationStep? Before { get; init; }

    /// <summary>The key of a handover that must run first.</summary>
    public string? AfterHandover { get; init; }

    /// <summary>
    /// False while the handover is on the data migrations page and only the button runs it. True once its retirement PR
    /// has merged: from then on start-up runs it.
    /// </summary>
    public bool Retired { get; init; }

    /// <summary>
    /// Runs after a button press, for the section to reload what it caches: the statements do not go through its
    /// services. Not run at start-up, where nothing is cached yet.
    /// </summary>
    public Func<IServiceProvider, CancellationToken, Task>? Reload { get; init; }

    /// <summary>
    /// The handover as an entry on the data migrations page: its pending rows, and an Apply that runs the statements for
    /// the acting admin, writes one audit entry per changed row and calls <see cref="Reload"/>.
    /// </summary>
    public DataMigration AsDataMigration() => new(
        Key, Section, Title, Retires,
        (services, ct) => HandoverRunner.ReadPendingAsync(services, this, ct),
        (services, actorUserId, ct) => HandoverRunner.ApplyAsync(services, this, actorUserId, ct));
}

/// <summary>One migration in one section's chain.</summary>
/// <param name="Section">The section's migration name, <c>Teams</c> for <c>TeamsDbContext</c>.</param>
/// <param name="Migration">The migration id, <c>20261120101500_DropGovernanceTeams</c>.</param>
public sealed record MigrationStep(string Section, string Migration);
