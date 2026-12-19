using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The role-renames handover against the real tables, run the way the Apply button runs it. Start-up runs the same
/// statement on other deployments once it is retired.
/// </summary>
public class RoleRenamesHandoverTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Key = "auth.role-renames";

    [HumansFact(Timeout = 180000)]
    public async Task Apply_FormerNames_RewritesEveryRow()
    {
        var active = Guid.NewGuid();
        var ended = Guid.NewGuid();
        var both = Guid.NewGuid();
        var current = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO auth_role_assignments ("Id", "UserId", "RoleName", "ValidFrom", "ValidTo", "CreatedAt", "CreatedByUserId")
            VALUES
                (gen_random_uuid(), '{active}', 'CampAdmin', now() - interval '30 days', NULL, now(), '{active}'),
                (gen_random_uuid(), '{ended}', 'HumanAdmin', now() - interval '30 days', now() - interval '29 days', now(), '{ended}'),
                (gen_random_uuid(), '{both}', 'TicketAdmin', now() - interval '30 days', NULL, now(), '{both}'),
                (gen_random_uuid(), '{both}', 'TicketsAdmin', now() - interval '1 day', NULL, now(), '{both}'),
                (gen_random_uuid(), '{current}', 'CampsAdmin', now() - interval '30 days', NULL, now(), '{current}');
            INSERT INTO auth_role_permissions ("Id", "RoleName", "PermissionKey") VALUES (gen_random_uuid(), 'CampAdmin', 'Camps.Manage');
            """);

        (await PendingAsync()).Should().BeEquivalentTo(
        [
            (active, "CampAdmin", "CampsAdmin"),
            (ended, "HumanAdmin", "UsersAdmin"),
            (both, "TicketAdmin", "TicketsAdmin"),
        ]);

        (await ApplyAsync()).Should().Be(3);

        (await NamesAsync(active)).Should().Be("CampsAdmin");
        (await NamesAsync(ended)).Should().Be("UsersAdmin");
        (await ScalarAsync($"""SELECT ("ValidTo" IS NOT NULL)::text FROM auth_role_assignments WHERE "UserId" = '{ended}'"""))
            .Should().Be("true", "an ended row stays ended");
        (await NamesAsync(both)).Should().Be("TicketsAdmin,TicketsAdmin", "a row is rewritten, never merged or dropped");
        (await NamesAsync(current)).Should().Be("CampsAdmin");
        (await ScalarAsync("""SELECT string_agg("RoleName", ',') FROM auth_role_permissions WHERE "PermissionKey" = 'Camps.Manage'"""))
            .Should().Be("CampAdmin", "role keys are left alone");
        (await ScalarAsync($"""SELECT "Description" FROM audit_log_entries WHERE "Action" = 'SystemRoleRenamed' AND "SubjectId" = '{active}'"""))
            .Should().Be("Role 'CampAdmin' stored as 'CampsAdmin'");
        (await ScalarAsync("""SELECT count(*)::text FROM audit_log_entries WHERE "Action" = 'SystemRoleRenamed'""")).Should().Be("3");

        (await PendingAsync()).Should().BeEmpty();
        (await ApplyAsync()).Should().Be(0);
    }

    private Backfill Migration(IServiceProvider services) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, Key, StringComparison.Ordinal))
        .AsBackfill();

    private async Task<IReadOnlyList<(Guid User, string Stored, string Current)>> PendingAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Migration(scope.ServiceProvider).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(r => (Guid.Parse(r[0]), r[1], r[2]))];
    }

    private async Task<int> ApplyAsync()
    {
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        return await Migration(scope.ServiceProvider).Apply(scope.ServiceProvider, admin, TestContext.Current.CancellationToken);
    }

    private Task<string?> NamesAsync(Guid userId) => ScalarAsync(
        $"""SELECT string_agg("RoleName", ',' ORDER BY "RoleName") FROM auth_role_assignments WHERE "UserId" = '{userId}'""");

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
