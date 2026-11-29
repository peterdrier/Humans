using System.Reflection;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Data;
using Humans.Base.Interfaces;
using Humans.Web.Extensions;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Humans.Web.Tests.Architecture;

/// <summary>
/// A SQL copy runs unseen on other deployments, against whatever the migrations have made of its tables by then.
/// These rules fail the build when a registration and the migration chains disagree
/// (<c>docs/architecture/database-changes.md</c>).
/// </summary>
public class SqlCopyRegistrationTests
{
    /// <summary>One migration in a section's chain, with the tables it creates, removes, renames or rewrites.</summary>
    internal sealed record ChainStep(string Section, string Migration, IReadOnlyList<string> Tables);

    private static readonly Regex TableInSql = new(
        @"\b(?:FROM|JOIN|UPDATE|INTO|USING)\s+(?:ONLY\s+)?""?(?<table>[A-Za-z_][A-Za-z0-9_]*)\b",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(2));

    private static readonly Regex TextLiteral = new(
        "'(?:[^']|'')*'", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(2));

    private static readonly Regex NamedSubquery = new(
        @"\b(?<name>[A-Za-z_][A-Za-z0-9_]*)\s+AS\s+(?:NOT\s+)?(?:MATERIALIZED\s+)?\(",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(2));

    [HumansFact]
    public void Registrations_AgainstTheMigrations_Agree()
    {
        var sections = SectionDiscoveryExtensions.ShippedSections().Select(s => s.Section).ToList();
        var copies = sections.OfType<ISectionSqlCopies>().SelectMany(s => s.SqlCopies()).ToList();
        var dataMigrationKeys = sections.OfType<ISectionDataMigrations>()
            .SelectMany(s => s.Migrations()).Select(m => m.Key).ToList();

        Violations(copies, dataMigrationKeys, ShippedChains()).Should().BeEmpty();
    }

    [HumansFact]
    public void Violations_CopyInStep_ReportsNothing() =>
        Violations([Copy()], ["users.other"], Chains).Should().BeEmpty();

    [HumansFact]
    public void Violations_KeyUsedTwice_Reports() =>
        Violations([Copy()], ["new.move"], Chains).Should().ContainSingle()
            .Which.Should().Contain("used by more than one");

    [HumansFact]
    public void Violations_UnknownMigration_Reports() =>
        Violations([Copy() with { Before = new MigrationStep("Old", "3_Gone") }], [], Chains)
            .Should().Contain(v => v.Contains("Old/3_Gone, which does not exist"));

    [HumansFact]
    public void Violations_UnknownAfterCopy_Reports() =>
        Violations([Copy() with { AfterCopy = "new.first" }], [], Chains)
            .Should().ContainSingle().Which.Should().Contain("new.first, which is not registered");

    [HumansFact]
    public void Violations_UndeclaredTable_Reports() =>
        Violations([Copy() with { PendingSql = "SELECT 1 FROM old_things JOIN elsewhere e ON true" }], [], Chains)
            .Should().ContainSingle().Which.Should().Contain("reads or writes elsewhere");

    [HumansFact]
    public void Violations_TableChangedAfterTheCopy_Reports() =>
        Violations(
                [Copy()],
                [],
                [.. Chains, new ChainStep("New", "2_RenameColumn", ["new_things"])])
            .Should().ContainSingle().Which.Should().Contain("New/2_RenameColumn changes new_things");

    [HumansFact]
    public void Violations_TableChangedPastTheDrop_ReportsNothing() =>
        Violations(
                [Copy()],
                [],
                [.. Chains, new ChainStep("Old", "3_Later", ["old_things"])])
            .Should().BeEmpty();

    private static readonly IReadOnlyList<ChainStep> Chains =
    [
        new("New", "1_Create", ["new_things"]),
        new("Old", "1_Create", ["old_things"]),
        new("Old", "2_Drop", ["old_things"]),
    ];

    private static SqlCopy Copy() => new(
        "new.move", "New", "Move", "old_things",
        "WITH left_over AS (SELECT id FROM old_things) SELECT id FROM left_over",
        ["INSERT INTO new_things SELECT id FROM old_things RETURNING 'Moved' AS action"],
        ["old_things", "new_things"],
        [new AuditActionDefinition("Moved", AuditKept.Forever)],
        [new MigrationStep("New", "1_Create"), new MigrationStep("Old", "1_Create")])
    {
        Before = new MigrationStep("Old", "2_Drop"),
    };

    internal static IReadOnlyList<string> Violations(
        IReadOnlyList<SqlCopy> copies, IReadOnlyCollection<string> dataMigrationKeys, IReadOnlyList<ChainStep> chains)
    {
        var found = new List<string>();

        found.AddRange(copies.Select(c => c.Key).Concat(dataMigrationKeys)
            .GroupBy(k => k, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => $"Key {g.Key} is used by more than one copy or data migration."));

        foreach (var copy in copies)
        {
            var named = copy.Before is null ? copy.After : [.. copy.After, copy.Before];
            found.AddRange(named
                .Where(step => !chains.Any(c => Same(c, step)))
                .Select(step => $"{copy.Key} names migration {step.Section}/{step.Migration}, which does not exist."));

            if (copy.AfterCopy is { } first && !copies.Any(c => string.Equals(c.Key, first, StringComparison.Ordinal)))
                found.Add($"{copy.Key} runs after copy {first}, which is not registered.");

            var declared = copy.Tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
            found.AddRange(TablesIn([copy.PendingSql, .. copy.Statements])
                .Where(table => !declared.Contains(table))
                .Select(table => $"{copy.Key} reads or writes {table} without declaring it in Tables."));

            found.AddRange(chains
                .Where(step => step.Tables.Any(declared.Contains) && RunsUnseenBy(copy, step))
                .Select(step =>
                    $"{copy.Key}: migration {step.Section}/{step.Migration} changes "
                    + $"{string.Join(", ", step.Tables.Where(declared.Contains))} after the copy's place in the chain. "
                    + "Check the statements still work, then name that migration in After."));
        }

        return found;
    }

    /// <summary>
    /// True when the copy can run on a database where <paramref name="step"/> is applied without having said so: the
    /// step is later than the copy's After in that section, and is neither the Before nor past it.
    /// </summary>
    private static bool RunsUnseenBy(SqlCopy copy, ChainStep step)
    {
        if (copy.Before is { } before && string.Equals(before.Section, step.Section, StringComparison.Ordinal)
            && string.CompareOrdinal(step.Migration, before.Migration) >= 0)
            return false;

        var after = copy.After.FirstOrDefault(a => string.Equals(a.Section, step.Section, StringComparison.Ordinal));
        return after is null || string.CompareOrdinal(step.Migration, after.Migration) > 0;
    }

    private static bool Same(ChainStep chain, MigrationStep step) =>
        string.Equals(chain.Section, step.Section, StringComparison.Ordinal)
        && string.Equals(chain.Migration, step.Migration, StringComparison.Ordinal);

    private static IEnumerable<string> TablesIn(IEnumerable<string> sql)
    {
        var text = TextLiteral.Replace(string.Join('\n', sql), "''");
        var subqueries = NamedSubquery.Matches(text).Select(m => m.Groups["name"].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return TableInSql.Matches(text).Select(m => m.Groups["table"].Value)
            .Where(table => !subqueries.Contains(table))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every shipped migration, read from the compiled migration classes.</summary>
    private static IReadOnlyList<ChainStep> ShippedChains() =>
    [
        .. SectionDiscoveryExtensions.SectionAssemblies()
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false } && t.IsSubclassOf(typeof(Migration)))
            .Select(t => (
                Type: t,
                Id: t.GetCustomAttribute<MigrationAttribute>()?.Id,
                Context: t.GetCustomAttribute<DbContextAttribute>()?.ContextType))
            .Where(m => m.Id is not null && m.Context is not null)
            .Select(m =>
            {
                var migration = (Migration)Activator.CreateInstance(m.Type)!;
                migration.ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
                return new ChainStep(
                    SectionMigrationsHistory.NameFor(m.Context!),
                    m.Id!,
                    [.. migration.UpOperations.SelectMany(TablesOf).Distinct(StringComparer.Ordinal)]);
            }),
    ];

    private static string[] TablesOf(MigrationOperation operation) => operation switch
    {
        CreateTableOperation o => [o.Name],
        DropTableOperation o => [o.Name],
        RenameTableOperation o => o.NewName is null ? [o.Name] : [o.Name, o.NewName],
        DropColumnOperation o => [o.Table],
        RenameColumnOperation o => [o.Table],
        AlterColumnOperation o => [o.Table],
        DeleteDataOperation o => [o.Table],
        UpdateDataOperation o => [o.Table],
        _ => [],
    };
}
