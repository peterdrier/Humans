using AwesomeAssertions;
using Humans.Base.Hosting;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Infrastructure;

/// <summary>
/// Stopping a section in front of one migration, against real Postgres, on a chain where the stop sits below a
/// migration the database already has: the case where EF's own <c>MigrateAsync(target)</c> reverts.
/// </summary>
public sealed class SectionMigrationRunnerStopTests(HumansTestDatabase database)
{
    private const string Created = "20260101000000_Created";
    private const string LatePlain = "20260102000000_LatePlain";
    private const string LateDrop = "20260103000000_LateDrop";
    private const string AlreadyApplied = "20260104000000_AlreadyApplied";
    private const string Newest = "20260105000000_Newest";

    [HumansFact]
    public async Task MigrateAsync_StopBelowAppliedMigration_UndoesNothing()
    {
        var connectionString = await CreateDatabaseWithLateMigrationsAsync("stop_undoes_nothing");

        await MigrateAsync(connectionString, stopBefore: LateDrop);

        (await HistoryAsync(connectionString)).Should().Equal(Created, LatePlain, AlreadyApplied);
        (await TablesAsync(connectionString)).Should().Equal("chain_applied", "chain_created", "chain_late");
    }

    [HumansFact]
    public async Task MigrateAsync_AfterStop_AppliesTheRest()
    {
        var connectionString = await CreateDatabaseWithLateMigrationsAsync("stop_then_rest");
        await MigrateAsync(connectionString, stopBefore: LateDrop);

        await MigrateAsync(connectionString, stopBefore: null);

        (await HistoryAsync(connectionString)).Should().Equal(Created, LatePlain, LateDrop, AlreadyApplied, Newest);
        (await TablesAsync(connectionString)).Should().Equal("chain_applied", "chain_late", "chain_newest");
    }

    [HumansFact]
    public async Task ApplyAsync_AlreadyApplied_DoesNothing()
    {
        var connectionString = await database.CreateEmptyDatabaseAsync(
            "apply_twice", TestContext.Current.CancellationToken);
        await MigrateAsync(connectionString, stopBefore: LatePlain);
        await using var db = CreateContext(connectionString);

        await SectionMigrationRunner.ApplyAsync(db, Created, TestContext.Current.CancellationToken);

        (await HistoryAsync(connectionString)).Should().Equal(Created);
    }

    /// <summary>
    /// A database that has <see cref="Created"/> and <see cref="AlreadyApplied"/> but neither migration between them:
    /// what a deployment looks like when two older-dated migrations merge after it last updated.
    /// </summary>
    private async Task<string> CreateDatabaseWithLateMigrationsAsync(string name)
    {
        var connectionString = await database.CreateEmptyDatabaseAsync(name, TestContext.Current.CancellationToken);
        await MigrateAsync(connectionString, stopBefore: LatePlain);
        await using var db = CreateContext(connectionString);
        await SectionMigrationRunner.ApplyAsync(db, AlreadyApplied, TestContext.Current.CancellationToken);
        return connectionString;
    }

    private static async Task MigrateAsync(string connectionString, string? stopBefore)
    {
        await using var db = CreateContext(connectionString);
        await SectionMigrationRunner.MigrateAsync(
            db, "chain_created", NullLogger.Instance, _ => Task.CompletedTask, TestContext.Current.CancellationToken,
            stopBefore is null ? null : new HashSet<string>(StringComparer.Ordinal) { stopBefore });
    }

    private static ChainDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<ChainDbContext>()
            .UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(ChainDbContext).Assembly.GetName().Name);
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory_Chain");
            })
            .Options);

    private static Task<List<string>> HistoryAsync(string connectionString) =>
        ListAsync(connectionString, """SELECT "MigrationId" FROM "__EFMigrationsHistory_Chain" ORDER BY 1""");

    private static Task<List<string>> TablesAsync(string connectionString) =>
        ListAsync(connectionString,
            "SELECT table_name::text FROM information_schema.tables " +
            "WHERE table_schema = 'public' AND table_name LIKE 'chain\\_%' ORDER BY 1");

    private static async Task<List<string>> ListAsync(string connectionString, string sql)
    {
        var values = new List<string>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private sealed class ChainDbContext(DbContextOptions<ChainDbContext> options) : DbContext(options);

    [DbContext(typeof(ChainDbContext))]
    [Migration(Created)]
    [UsedImplicitly]
    private sealed class CreatedMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => CreateTable(migrationBuilder, "chain_created");

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("chain_created");
    }

    [DbContext(typeof(ChainDbContext))]
    [Migration(LatePlain)]
    [UsedImplicitly]
    private sealed class LatePlainMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => CreateTable(migrationBuilder, "chain_late");

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("chain_late");
    }

    [DbContext(typeof(ChainDbContext))]
    [Migration(LateDrop)]
    [UsedImplicitly]
    private sealed class LateDropMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("chain_created");

        protected override void Down(MigrationBuilder migrationBuilder) => CreateTable(migrationBuilder, "chain_created");
    }

    [DbContext(typeof(ChainDbContext))]
    [Migration(AlreadyApplied)]
    [UsedImplicitly]
    private sealed class AlreadyAppliedMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => CreateTable(migrationBuilder, "chain_applied");

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("chain_applied");
    }

    [DbContext(typeof(ChainDbContext))]
    [Migration(Newest)]
    [UsedImplicitly]
    private sealed class NewestMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => CreateTable(migrationBuilder, "chain_newest");

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("chain_newest");
    }

    private static void CreateTable(MigrationBuilder migrationBuilder, string name) =>
        migrationBuilder.CreateTable(name, table => new { Id = table.Column<int>() });
}
