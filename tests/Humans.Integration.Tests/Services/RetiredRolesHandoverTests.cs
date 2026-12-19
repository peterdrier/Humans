using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The end-retired-roles handover against the real tables, run the way the Apply button runs it. Start-up runs the
/// same statement on other deployments once it is retired.
/// </summary>
public class RetiredRolesHandoverTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Key = "auth.end-retired-roles";

    [HumansFact(Timeout = 180000)]
    public async Task Apply_ActiveRetiredRoles_EndsThem()
    {
        var noInfo = Guid.NewGuid();
        var feedback = Guid.NewGuid();
        var ended = Guid.NewGuid();
        var future = Guid.NewGuid();
        var board = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO auth_role_assignments ("Id", "UserId", "RoleName", "ValidFrom", "ValidTo", "CreatedAt", "CreatedByUserId")
            VALUES
                (gen_random_uuid(), '{noInfo}', 'ShiftsNoInfo', now() - interval '30 days', NULL, now(), '{noInfo}'),
                (gen_random_uuid(), '{feedback}', 'FeedbackAdmin', now() - interval '30 days', now() + interval '30 days', now(), '{feedback}'),
                (gen_random_uuid(), '{ended}', 'NoInfoAdmin', now() - interval '30 days', now() - interval '29 days', now(), '{ended}'),
                (gen_random_uuid(), '{future}', 'ShiftsNoInfo', now() + interval '1 day', NULL, now(), '{future}'),
                (gen_random_uuid(), '{board}', 'Board', now() - interval '30 days', NULL, now(), '{board}');
            """);

        (await PendingAsync()).Should().BeEquivalentTo([(noInfo, "ShiftsNoInfo"), (feedback, "FeedbackAdmin")]);

        (await ApplyAsync()).Should().Be(2);

        (await EndedAsync(noInfo)).Should().Be("true");
        (await EndedAsync(feedback)).Should().Be("true");
        (await ScalarAsync($"""SELECT ("ValidTo" < now() - interval '28 days')::text FROM auth_role_assignments WHERE "UserId" = '{ended}'"""))
            .Should().Be("true", "an ended row keeps its end");
        (await ScalarAsync($"""SELECT ("ValidTo" IS NULL)::text FROM auth_role_assignments WHERE "UserId" = '{future}'"""))
            .Should().Be("true", "a role not started yet is not active");
        (await ScalarAsync($"""SELECT ("ValidTo" IS NULL)::text FROM auth_role_assignments WHERE "UserId" = '{board}'"""))
            .Should().Be("true");
        (await ScalarAsync($"""SELECT "Description" FROM audit_log_entries WHERE "Action" = 'RoleRevoked' AND "SubjectId" = '{noInfo}'"""))
            .Should().Be("'ShiftsNoInfo' (retired role)");

        (await PendingAsync()).Should().BeEmpty();
        (await ApplyAsync()).Should().Be(0);
    }

    private Backfill Migration(IServiceProvider services) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, Key, StringComparison.Ordinal))
        .AsBackfill();

    private async Task<IReadOnlyList<(Guid User, string Stored)>> PendingAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Migration(scope.ServiceProvider).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(r => (Guid.Parse(r[0]), r[1]))];
    }

    private async Task<int> ApplyAsync()
    {
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        return await Migration(scope.ServiceProvider).Apply(scope.ServiceProvider, admin, TestContext.Current.CancellationToken);
    }

    private Task<string?> EndedAsync(Guid userId) => ScalarAsync(
        $"""SELECT ("ValidTo" <= now())::text FROM auth_role_assignments WHERE "UserId" = '{userId}'""");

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
