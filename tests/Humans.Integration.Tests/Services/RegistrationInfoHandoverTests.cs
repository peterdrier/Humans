using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The registration-info handover against the real tables, run the way the Apply button runs it. Start-up runs the
/// same statement on other deployments once it is retired.
/// </summary>
public class RegistrationInfoHandoverTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Key = "camps.registration-info-from-city-planning";

    private const string EmptyJson = "{}";

    [HumansFact(Timeout = 180000)]
    public async Task Apply_NeverSetEvents_CopiesCityPlanningText()
    {
        var yearOwner = await SeedEventAsync(2091, "2091-07-01");
        var laterSameYear = await SeedEventAsync(2091, "2091-09-01");
        var stamped = await SeedEventAsync(2092, "2092-07-01");
        var cleared = await SeedEventAsync(2093, "2093-07-01");
        var blank = await SeedEventAsync(2094, "2094-07-01");
        var deleted = await SeedEventAsync(2095, "2095-07-01", status: "Deleted");
        await SeedCityPlanningAsync(null, 2091, "  Bring water.  ");
        await SeedCityPlanningAsync(stamped, 2092, "Stamped text");
        await SeedCityPlanningAsync(cleared, 2093, "Never copied");
        await SeedCityPlanningAsync(blank, 2094, "   ");
        await SeedCityPlanningAsync(deleted, 2095, "Deleted event");
        await ExecuteAsync($"""
            INSERT INTO camp_event_settings ("EventSettingsId", "RegistrationOpen", "RegistrationInfo")
            VALUES ('{stamped}', true, NULL), ('{cleared}', true, '');
            """);

        var listed = await PendingEventIdsAsync();
        listed.Should().Contain([yearOwner, stamped]).And.NotContain([laterSameYear, cleared, blank, deleted]);

        await ApplyAsync();

        (await ScalarAsync($"""SELECT "RegistrationInfo" || '|' || "RegistrationOpen" FROM camp_event_settings WHERE "EventSettingsId" = '{yearOwner}'"""))
            .Should().Be("Bring water.|false");
        (await ScalarAsync($"""SELECT "RegistrationInfo" || '|' || "RegistrationOpen" FROM camp_event_settings WHERE "EventSettingsId" = '{stamped}'"""))
            .Should().Be("Stamped text|true");
        (await ScalarAsync($"""SELECT "RegistrationInfo" FROM camp_event_settings WHERE "EventSettingsId" = '{cleared}'"""))
            .Should().Be("");
        (await ScalarAsync($"""SELECT count(*) FROM camp_event_settings WHERE "EventSettingsId" IN ('{laterSameYear}', '{blank}', '{deleted}')"""))
            .Should().Be("0");
        (await ScalarAsync($"""
            SELECT "SubjectType" || '|' || "Description"
            FROM audit_log_entries WHERE "Action" = 'CampRegistrationInfoUpdated' AND "SubjectId" = '{yearOwner}'
            """)).Should().Be($"CampEventSettings|Updated the registration info for Event {yearOwner:N}");

        (await PendingEventIdsAsync()).Should().BeEmpty();
        (await ApplyAsync()).Should().Be(0);
    }

    private async Task<Guid> SeedEventAsync(int year, string gateOpening, string status = "Inactive")
    {
        var id = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO settings_events ("Id", "EventName", "Year", "GateOpeningDate", "Status", "TimeZoneId",
                "BuildStartOffset", "EventEndOffset", "StrikeEndOffset", "EarlyEntryCapacity", "CreatedAt", "UpdatedAt")
            VALUES ('{id}', 'Event {id:N}', {year}, '{gateOpening}', '{status}', 'Europe/Madrid', -14, 6, 9, '{EmptyJson}', now(), now());
            """);
        return id;
    }

    private Task SeedCityPlanningAsync(Guid? eventId, int year, string info) => ExecuteAsync($"""
        INSERT INTO city_settings ("Id", "EventSettingsId", "Year", "IsContainerPlacementOpen", "RegistrationInfo", "UpdatedAt")
        VALUES (gen_random_uuid(), {(eventId is { } id ? $"'{id}'" : "NULL")}, {year}, false, '{info}', now());
        """);

    private Backfill Migration(IServiceProvider services) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, Key, StringComparison.Ordinal))
        .AsBackfill();

    private async Task<IReadOnlyList<Guid>> PendingEventIdsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Migration(scope.ServiceProvider).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(r => Guid.Parse(r[0]))];
    }

    private async Task<int> ApplyAsync()
    {
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        return await Migration(scope.ServiceProvider).Apply(scope.ServiceProvider, admin, TestContext.Current.CancellationToken);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        return (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))?.ToString();
    }
}
