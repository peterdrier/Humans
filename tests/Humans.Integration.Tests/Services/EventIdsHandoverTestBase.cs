using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// Seeds and runs the event-ids handovers the way the Apply button runs them. Each gives a row with no event id the
/// earliest live event of its year, and leaves a year with no live event alone. Start-up runs the same statements on
/// other deployments.
/// </summary>
public abstract class EventIdsHandoverTestBase(HumansTestDatabase database) : IntegrationTestBase(database)
{
    // Far-future years, clear of anything the dev seed holds.
    protected const int Year = 2091;
    protected const int DeletedOnlyYear = 2092;
    protected const int NoEventYear = 2093;

    private const string EmptyJson = "{}";

    protected static readonly Guid Earliest = Guid.NewGuid();
    protected static readonly Guid Later = Guid.NewGuid();
    private static readonly Guid Withdrawn = Guid.NewGuid();
    private static readonly Guid WithdrawnOnly = Guid.NewGuid();

    /// <summary>
    /// Two live events in <see cref="Year"/> and an earlier deleted one, which must lose; one deleted event in
    /// <see cref="DeletedOnlyYear"/>; none in <see cref="NoEventYear"/>.
    /// </summary>
    protected Task SeedEventsAsync() => ExecuteAsync($"""
        INSERT INTO settings_events ("Id", "EventName", "Year", "TimeZoneId", "GateOpeningDate", "BuildStartOffset",
            "EventEndOffset", "StrikeEndOffset", "EarlyEntryCapacity", "Status", "CreatedAt", "UpdatedAt") VALUES
            ('{Later}', 'Burn {Year} B', {Year}, 'Europe/Madrid', '{Year}-08-01', -7, 6, 9, '{EmptyJson}', 'Inactive', now(), now()),
            ('{Earliest}', 'Burn {Year} A', {Year}, 'Europe/Madrid', '{Year}-07-01', -7, 6, 9, '{EmptyJson}', 'Inactive', now(), now()),
            ('{Withdrawn}', 'Burn {Year} withdrawn', {Year}, 'Europe/Madrid', '{Year}-06-01', -7, 6, 9, '{EmptyJson}', 'Deleted', now(), now()),
            ('{WithdrawnOnly}', 'Burn {DeletedOnlyYear}', {DeletedOnlyYear}, 'Europe/Madrid', '{DeletedOnlyYear}-07-01', -7, 6, 9, '{EmptyJson}', 'Deleted', now(), now());
        """);

    protected async Task<int> ApplyAsync(string key)
    {
        var ct = TestContext.Current.CancellationToken;
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        return await Handover(scope.ServiceProvider, key).Apply(scope.ServiceProvider, admin, ct);
    }

    protected async Task<IReadOnlyList<string>> PendingFirstColumnAsync(string key)
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Handover(scope.ServiceProvider, key).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(r => r[0])];
    }

    private static Backfill Handover(IServiceProvider services, string key) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, key, StringComparison.Ordinal))
        .AsBackfill();

    protected Task<string?> EventIdAsync(string table, string idColumn, Guid id) =>
        ScalarAsync($"""SELECT "EventSettingsId"::text FROM {table} WHERE "{idColumn}" = '{id}'""");

    protected Task<string?> PlacementEventIdAsync(Guid container, int year) =>
        ScalarAsync($"""SELECT "EventSettingsId"::text FROM container_placements WHERE "ContainerId" = '{container}' AND "Year" = {year}""");

    protected Task<string?> AuditAsync(string action, Guid subject) =>
        ScalarAsync($"""SELECT "Description" FROM audit_log_entries WHERE "Action" = '{action}' AND "SubjectId" = '{subject}'""");

    protected async Task ExecuteAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    protected async Task<string?> ScalarAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
    }
}
