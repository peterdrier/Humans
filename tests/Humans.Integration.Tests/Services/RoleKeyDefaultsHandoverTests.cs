using AwesomeAssertions;
using Humans.Auth.Data;
using Humans.Auth.Services;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The role key copy against the real table, run the way the Apply button runs it. Start-up runs the same statement
/// on other deployments once it is retired.
/// </summary>
public class RoleKeyDefaultsHandoverTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 180000)]
    public async Task Apply_RoleCarryingKeys_AddsOnlyTheMissingDefaults()
    {
        await ExecuteAsync("""
            DELETE FROM auth_role_permissions;
            INSERT INTO auth_role_permissions ("Id", "RoleName", "PermissionKey") VALUES
                (gen_random_uuid(), 'TeamsAdmin', 'Teams.Manage'),
                (gen_random_uuid(), 'TeamsAdmin', 'Tasks.Manage');
            """);
        var missing = RoleKeyDefaultsHandover.Defaults.Where(d => d != ("TeamsAdmin", "Teams.Manage")).ToList();

        (await PendingAsync()).Should().BeEquivalentTo(missing);
        (await ApplyAsync()).Should().Be(missing.Count);

        (await StoredAsync()).Should().BeEquivalentTo([.. RoleKeyDefaultsHandover.Defaults, ("TeamsAdmin", "Tasks.Manage")]);
        (await ScalarAsync("""
            SELECT count(*)::text FROM audit_log_entries
            WHERE "Action" = 'SystemRolePermissionAdded' AND "Description" LIKE '%through the code default'
            """)).Should().Be(missing.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        (await ScalarAsync("""
            SELECT "Description" FROM audit_log_entries
            WHERE "Action" = 'SystemRolePermissionAdded' AND "Description" LIKE '''Shifts.Manage''%'
            """)).Should().Be("'Shifts.Manage' added to system role 'ShiftsAdmin', which held it through the code default");

        // The copy did not go through Auth's service, so its cached keys are reloaded.
        (await Factory.Services.GetRequiredService<CachingSystemRoleService>()
                .GetRolePermissionsAsync(TestContext.Current.CancellationToken))
            .Select(p => (p.RoleName, p.PermissionKey)).Should().Contain(("ShiftsAdmin", "Shifts.Manage"));

        (await PendingAsync()).Should().BeEmpty();
        (await ApplyAsync()).Should().Be(0);
        (await StoredAsync()).Should().HaveCount(RoleKeyDefaultsHandover.Defaults.Count + 1);
    }

    private static Backfill Copy(IServiceProvider services) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, RoleKeyDefaultsHandover.Key, StringComparison.Ordinal))
        .AsBackfill();

    private async Task<IReadOnlyList<(string Role, string PermissionKey)>> PendingAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Copy(scope.ServiceProvider).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(row => (row[0], row[1]))];
    }

    private async Task<int> ApplyAsync()
    {
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        return await Copy(scope.ServiceProvider).Apply(scope.ServiceProvider, admin, TestContext.Current.CancellationToken);
    }

    private async Task<IReadOnlyList<(string Role, string PermissionKey)>> StoredAsync()
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>()
            .CreateCommand("""SELECT "RoleName", "PermissionKey" FROM auth_role_permissions""");
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<(string, string)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            rows.Add((reader.GetString(0), reader.GetString(1)));
        return rows;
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
