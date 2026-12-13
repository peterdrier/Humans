using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Humans.Users.Contracts;
using Humans.Users.Data;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The tombstone-state handover against the real tables, run the way the Apply button runs it. Start-up runs the same
/// statement on other deployments once it is retired.
/// </summary>
public class TombstoneStateHandoverTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Key = "users.tombstone-state";

    [HumansFact(Timeout = 180000)]
    public async Task Apply_ColumnTombstones_StoresTheirState()
    {
        var erased = await SeedUserAsync(u => u.Email = $"deleted-{u.Id:N}@deleted.local");
        var merged = await SeedUserAsync(u => u.MergedAt = Instant.FromUtc(2026, 1, 1, 0, 0));
        var purged = await SeedUserAsync(u => u.Email = "someone@purged.local");
        var live = await SeedUserAsync(_ => { });

        (await PendingIdsAsync()).Should().Contain([erased, merged, purged]).And.NotContain(live);
        await ApplyAsync();

        (await StateAsync(erased)).Should().Be(nameof(UserState.Deleted));
        (await StateAsync(merged)).Should().Be(nameof(UserState.Merged));
        (await StateAsync(purged)).Should().Be(nameof(UserState.Deleted));
        (await StateAsync(live)).Should().Be(nameof(UserState.Active));
        (await ScalarAsync($"""SELECT "Description" FROM audit_log_entries WHERE "Action" = 'TombstoneStateRecorded' AND "SubjectId" = '{erased}'"""))
            .Should().Be("State Active stored as Deleted, the tombstone its columns held");
        (await PendingIdsAsync()).Should().BeEmpty();
    }

    private async Task<Guid> SeedUserAsync(Action<User> shape)
    {
        var id = Guid.NewGuid();
        var user = new User
        {
            Id = id,
            UserName = $"tombstone-{id:N}@example.org",
            Email = $"tombstone-{id:N}@example.org",
            BurnerName = "Seeded",
            CreatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
            State = UserState.Active,
        };
        shape(user);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
        db.Users.Add(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    private DataMigration Migration(IServiceProvider services) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, Key, StringComparison.Ordinal))
        .AsDataMigration();

    private async Task<IReadOnlyList<Guid>> PendingIdsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Migration(scope.ServiceProvider).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(r => Guid.Parse(r[0]))];
    }

    private async Task ApplyAsync()
    {
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        await Migration(scope.ServiceProvider).Apply(scope.ServiceProvider, admin, TestContext.Current.CancellationToken);
    }

    private async Task<string?> StateAsync(Guid id) =>
        await ScalarAsync($"""SELECT "State" FROM users WHERE "Id" = '{id}'""");

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        return (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))?.ToString();
    }
}
