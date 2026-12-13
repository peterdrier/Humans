using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Data;
using Humans.Base.Hosting;
using JetBrains.Annotations;
using Humans.Base.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;
using Xunit;

namespace Humans.Integration.Tests.Infrastructure;

/// <summary>
/// handovers against real Postgres, at start-up and from the button, on two sections where the one that owns the
/// new place migrates first: <c>early_new</c> is filled from <c>late_old</c>, which the later section then drops.
/// </summary>
public sealed class HandoverTests(HumansTestDatabase database)
{
    private const string CreateNew = "20260101000000_CreateNew";
    private const string CreateOld = "20260101000000_CreateOld";
    private const string DropOld = "20260102000000_DropOld";

    private static readonly AuditActionDefinition Moved = new("TestHandoverMoved", AuditKept.Forever);

    private static readonly MigrationStep NewExists = new("EarlyChain", CreateNew);
    private static readonly MigrationStep OldExists = new("LateChain", CreateOld);
    private static readonly MigrationStep OldDropped = new("LateChain", DropOld);

    private const string MoveStatement = """
        INSERT INTO early_new ("Id", "Note")
        SELECT o."Id", o."Note" FROM late_old o
        WHERE NOT EXISTS (SELECT 1 FROM early_new n WHERE n."Id" = o."Id")
        RETURNING 'TestHandoverMoved' AS action, 'Thing' AS subject_type, "Id" AS subject_id, 'Moved ' || "Note" AS description
        """;

    /// <summary>Moves every <c>late_old</c> row into <c>early_new</c> before <c>late_old</c> is dropped.</summary>
    private static readonly Handover Move = new(
        "early.move-from-late", "Early", "Move the old rows", "The late_old table",
        """SELECT o."Id" FROM late_old o WHERE NOT EXISTS (SELECT 1 FROM early_new n WHERE n."Id" = o."Id")""",
        [MoveStatement],
        [Moved],
        [NewExists, OldExists])
    {
        Before = OldDropped,
        Retired = true,
    };

    /// <summary>Fills in empty notes in place: a handover with no drop, so it is looked at on every start.</summary>
    private static readonly Handover FillNotes = new(
        "early.fill-notes", "Early", "Fill empty notes", "Nothing",
        """SELECT "Id", 'filled' AS "New note" FROM early_new WHERE "Note" IS NULL""",
        [
            """
            UPDATE early_new SET "Note" = 'filled' WHERE "Note" IS NULL
            RETURNING 'TestHandoverMoved' AS action, 'Thing' AS subject_type, "Id" AS subject_id, 'Filled' AS description
            """,
        ],
        [Moved],
        [NewExists])
    {
        Retired = true,
    };

    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private int _snapshots;

    [HumansFact]
    public async Task RunChainsAsync_DropNamedByHandover_WaitsForTheHandover()
    {
        var connectionString = await CreateDatabaseWithOldRowAsync("copy_before_drop");

        await RunAsync(connectionString, Move);

        (await ScalarAsync(connectionString, """SELECT "Note" FROM early_new""")).Should().Be("kept");
        (await ScalarAsync(connectionString, "SELECT to_regclass('public.late_old')::text")).Should().BeNull();
        await _audit.Received(1).LogAsync(Moved, "Thing", Arg.Any<Guid>(), "Moved kept", "early.move-from-late");
    }

    [HumansFact]
    public async Task RunChainsAsync_NewDatabase_FinishesBothSections()
    {
        var connectionString = await database.CreateEmptyDatabaseAsync(
            "copy_new_database", TestContext.Current.CancellationToken);

        await RunAsync(connectionString, Move);

        (await ScalarAsync(connectionString, """SELECT count(*)::text FROM "__EFMigrationsHistory_LateChain" """))
            .Should().Be("2");
        (await ScalarAsync(connectionString, "SELECT count(*)::text FROM early_new")).Should().Be("0");
    }

    [HumansFact]
    public async Task RunChainsAsync_HandoverFails_HaltsBeforeTheDrop()
    {
        var connectionString = await CreateDatabaseWithOldRowAsync("copy_fails");
        var broken = Move with { Statements = [MoveStatement, "SELECT 1 FROM no_such_table"] };

        var run = () => RunAsync(connectionString, broken);

        (await run.Should().ThrowAsync<StartupHaltException>()).Which.Message.Should().Contain("early.move-from-late");
        (await ScalarAsync(connectionString, "SELECT count(*)::text FROM late_old")).Should().Be("1");
        (await ScalarAsync(connectionString, "SELECT count(*)::text FROM early_new")).Should().Be("0");
    }

    [HumansFact]
    public async Task RunChainsAsync_MigrationFails_Halts()
    {
        var connectionString = await CreateDatabaseWithOldRowAsync("migration_fails");
        await ExecuteAsync(connectionString, "DROP TABLE late_old");
        await using var late = CreateContext<LateChainDbContext>(connectionString);

        var run = () => DatabaseMigrationHostedService.RunChainsAsync(
            [(new SectionDbContextRegistration(typeof(LateChainDbContext), "late_old"), late)],
            [],
            NullLogger.Instance,
            _ => Task.CompletedTask,
            () => _audit,
            TestContext.Current.CancellationToken);

        (await run.Should().ThrowAsync<StartupHaltException>()).Which.Message.Should().Contain("late_old");
    }

    [HumansFact]
    public async Task RunChainsAsync_HandoverWaitsOnItsOwnDrop_Halts()
    {
        var connectionString = await database.CreateEmptyDatabaseAsync(
            "copy_stuck", TestContext.Current.CancellationToken);
        var stuck = Move with { After = [OldDropped] };

        var run = () => RunAsync(connectionString, stuck);

        (await run.Should().ThrowAsync<StartupHaltException>()).Which.Message.Should().Contain(DropOld);
    }

    [HumansFact]
    public async Task RunChainsAsync_HandoverWithNothingPending_TakesNoSnapshot()
    {
        var connectionString = await database.CreateEmptyDatabaseAsync(
            "copy_nothing_pending", TestContext.Current.CancellationToken);
        await RunAsync(connectionString, FillNotes);
        _snapshots = 0;

        await RunAsync(connectionString, FillNotes);

        _snapshots.Should().Be(0);
    }

    [HumansFact]
    public async Task RunChainsAsync_HandoverWithRowsPending_SnapshotsThenMovesThem()
    {
        var connectionString = await CreateDatabaseWithEmptyNoteAsync("copy_rows_pending");
        _snapshots = 0;

        await RunAsync(connectionString, FillNotes);

        _snapshots.Should().Be(1);
        (await ScalarAsync(connectionString, """SELECT "Note" FROM early_new""")).Should().Be("filled");
    }

    [HumansFact]
    public async Task AsDataMigration_Status_ListsEveryPendingRow()
    {
        var connectionString = await CreateDatabaseWithEmptyNoteAsync("copy_page_status");
        await using var services = BuildServices(connectionString);

        var status = await FillNotes.AsDataMigration().Status(services, TestContext.Current.CancellationToken);

        status.Columns.Should().Equal("Id", "New note");
        status.PendingRows.Should().ContainSingle().Which[1].Should().Be("filled");
    }

    [HumansFact]
    public async Task AsDataMigration_Apply_MovesRowsAsTheAdmin()
    {
        var connectionString = await CreateDatabaseWithEmptyNoteAsync("copy_page_apply");
        await using var services = BuildServices(connectionString);
        var admin = Guid.NewGuid();
        var reloaded = false;
        var handover = FillNotes with
        {
            Reload = (_, _) =>
            {
                reloaded = true;
                return Task.CompletedTask;
            },
        };

        var rows = await handover.AsDataMigration().Apply(services, admin, TestContext.Current.CancellationToken);

        rows.Should().Be(1);
        (await ScalarAsync(connectionString, """SELECT "Note" FROM early_new""")).Should().Be("filled");
        await _audit.Received(1).LogAsync(Moved, "Thing", Arg.Any<Guid>(), "Filled", admin);
        reloaded.Should().BeTrue();
    }

    /// <summary>A database with one <c>early_new</c> row whose note is empty.</summary>
    private async Task<string> CreateDatabaseWithEmptyNoteAsync(string name)
    {
        var connectionString = await database.CreateEmptyDatabaseAsync(name, TestContext.Current.CancellationToken);
        await RunAsync(connectionString, FillNotes);
        await ExecuteAsync(connectionString, """INSERT INTO early_new ("Id") VALUES (gen_random_uuid())""");
        return connectionString;
    }

    /// <summary>What the page hands a migration: the request's services, with the section contexts and the audit log.</summary>
    private ServiceProvider BuildServices(string connectionString) =>
        new ServiceCollection()
            .AddSingleton(new SectionDbContextRegistration(typeof(EarlyChainDbContext), "early_new"))
            .AddScoped(_ => CreateContext<EarlyChainDbContext>(connectionString))
            .AddSingleton(_audit)
            .BuildServiceProvider();

    /// <summary>A deployment that has the old table, with one row in it, and has not pulled the drop.</summary>
    private async Task<string> CreateDatabaseWithOldRowAsync(string name)
    {
        var connectionString = await database.CreateEmptyDatabaseAsync(name, TestContext.Current.CancellationToken);
        await using (var late = CreateContext<LateChainDbContext>(connectionString))
        {
            await SectionMigrationRunner.MigrateAsync(
                late, "late_old", NullLogger.Instance, _ => Task.CompletedTask,
                TestContext.Current.CancellationToken, new HashSet<string>(StringComparer.Ordinal) { DropOld });
        }

        await ExecuteAsync(connectionString, """INSERT INTO late_old ("Id", "Note") VALUES (gen_random_uuid(), 'kept')""");
        return connectionString;
    }

    private async Task RunAsync(string connectionString, Handover handover)
    {
        await using var early = CreateContext<EarlyChainDbContext>(connectionString);
        await using var late = CreateContext<LateChainDbContext>(connectionString);
        await DatabaseMigrationHostedService.RunChainsAsync(
            [
                (new SectionDbContextRegistration(typeof(EarlyChainDbContext), "early_new"), early),
                (new SectionDbContextRegistration(typeof(LateChainDbContext), "late_old"), late),
            ],
            [handover],
            NullLogger.Instance,
            _ =>
            {
                _snapshots++;
                return Task.CompletedTask;
            },
            () => _audit,
            TestContext.Current.CancellationToken);
    }

    private static TContext CreateContext<TContext>(string connectionString)
        where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>()
            .UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(TContext).Assembly.GetName().Name);
                npgsql.MigrationsHistoryTable(SectionMigrationsHistory.TableFor<TContext>());
            })
            .Options;
        return (TContext)Activator.CreateInstance(typeof(TContext), options)!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
    }

    private sealed class EarlyChainDbContext(DbContextOptions<EarlyChainDbContext> options) : DbContext(options);

    private sealed class LateChainDbContext(DbContextOptions<LateChainDbContext> options) : DbContext(options);

    [DbContext(typeof(EarlyChainDbContext))]
    [Migration(CreateNew)]
    [UsedImplicitly]
    private sealed class CreateNewMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => CreateTable(migrationBuilder, "early_new");
    }

    [DbContext(typeof(LateChainDbContext))]
    [Migration(CreateOld)]
    [UsedImplicitly]
    private sealed class CreateOldMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => CreateTable(migrationBuilder, "late_old");
    }

    [DbContext(typeof(LateChainDbContext))]
    [Migration(DropOld)]
    [UsedImplicitly]
    private sealed class DropOldMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("late_old");
    }

    private static void CreateTable(MigrationBuilder migrationBuilder, string name) =>
        migrationBuilder.CreateTable(
            name,
            table => new { Id = table.Column<Guid>(), Note = table.Column<string>(nullable: true) },
            constraints: table => table.PrimaryKey($"PK_{name}", row => row.Id));
}
