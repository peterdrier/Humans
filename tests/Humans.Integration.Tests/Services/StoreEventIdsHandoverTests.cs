using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Humans.Store.Contracts;
using Humans.Store.Data;
using Humans.Store.Domain;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The store.event-ids handover against the real tables, run the way the Apply button runs it. Start-up runs the same
/// statement on other deployments once it is retired. Years far from any seeded event keep other tests' rows out.
/// </summary>
public class StoreEventIdsHandoverTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Key = "store.event-ids";

    [HumansFact(Timeout = 180000)]
    public async Task Apply_UnstampedRows_GetEarliestLiveEventOfYear()
    {
        var early = Guid.NewGuid();
        var kept = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO settings_events ("Id", "EventName", "Year", "TimeZoneId", "GateOpeningDate", "BuildStartOffset",
                "EventEndOffset", "StrikeEndOffset", "EarlyEntryCapacity", "Status", "CreatedAt", "UpdatedAt")
            VALUES
                ('{early}', 'Early 1997', 1997, 'Europe/Madrid', '1997-05-01', -14, 6, 9, jsonb_build_object(), 'Inactive', now(), now()),
                (gen_random_uuid(), 'Late 1997', 1997, 'Europe/Madrid', '1997-09-01', -14, 6, 9, jsonb_build_object(), 'Inactive', now(), now()),
                (gen_random_uuid(), 'Deleted 1997', 1997, 'Europe/Madrid', '1997-01-01', -14, 6, 9, jsonb_build_object(), 'Deleted', now(), now());
            """);
        var product = await AddProductAsync(1997, null);
        var stamped = await AddProductAsync(1997, kept);
        var noEvent = await AddProductAsync(1998, null);
        var order = await AddOrderAsync(1997);
        var yearZero = await AddOrderAsync(0);

        var pending = await PendingIdsAsync();
        pending.Should().Contain([product, order]).And.NotContain([stamped, noEvent, yearZero]);

        (await ApplyAsync()).Should().BeGreaterThanOrEqualTo(2);

        (await ScalarAsync($"""SELECT "EventSettingsId"::text FROM store_products WHERE "Id" = '{product}'""")).Should().Be(early.ToString());
        (await ScalarAsync($"""SELECT "EventSettingsId"::text FROM store_orders WHERE "Id" = '{order}'""")).Should().Be(early.ToString());
        (await ScalarAsync($"""SELECT "EventSettingsId"::text FROM store_products WHERE "Id" = '{stamped}'""")).Should().Be(kept.ToString());
        (await ScalarAsync($"""SELECT "EventSettingsId"::text FROM store_products WHERE "Id" = '{noEvent}'""")).Should().BeNull();
        (await ScalarAsync($"""SELECT "EventSettingsId"::text FROM store_orders WHERE "Id" = '{yearZero}'""")).Should().BeNull();
        (await ScalarAsync($"""SELECT "Description" FROM audit_log_entries WHERE "Action" = 'StoreEventIdStamped' AND "SubjectId" = '{product}'"""))
            .Should().Be("Filed under Early 1997, the event of its year 1997");
        (await ScalarAsync($"""SELECT "SubjectType" FROM audit_log_entries WHERE "Action" = 'StoreEventIdStamped' AND "SubjectId" = '{order}'"""))
            .Should().Be("StoreOrder");
        (await PendingIdsAsync()).Should().BeEmpty();

        (await ApplyAsync()).Should().Be(0);
    }

    private async Task<Guid> AddProductAsync(int year, Guid? eventId)
    {
        var now = SystemClock.Instance.GetCurrentInstant();
        var product = new Product
        {
            Id = Guid.NewGuid(),
            Year = year,
            EventSettingsId = eventId,
            Name = $"Handover probe {year}",
            Description = "Seeded",
            UnitPriceEur = 10m,
            VatRatePercent = 21m,
            OrderableUntil = new LocalDate(year, 12, 31),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        db.Products.Add(product);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return product.Id;
    }

    private async Task<Guid> AddOrderAsync(int year)
    {
        var now = SystemClock.Instance.GetCurrentInstant();
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.NewGuid(),
            Year = year,
            State = OrderState.Open,
            CreatedAt = now,
            UpdatedAt = now,
        };
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return order.Id;
    }

    private static Backfill Migration(IServiceProvider services) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, Key, StringComparison.Ordinal))
        .AsBackfill();

    private async Task<IReadOnlyList<Guid>> PendingIdsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Migration(scope.ServiceProvider).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(r => Guid.Parse(r[1]))];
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
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is { } value and not DBNull
            ? value.ToString()
            : null;
    }
}
