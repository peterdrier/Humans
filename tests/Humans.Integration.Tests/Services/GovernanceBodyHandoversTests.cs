using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The three governance handovers against the real tables, run the way the Apply button runs them. Start-up runs the
/// same statements on other deployments, where nobody sees them fail.
/// </summary>
public class GovernanceBodyHandoversTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private static readonly Guid Member = Guid.NewGuid();

    [HumansFact(Timeout = 180000)]
    public async Task BodyLinksHandover_TeamWithGroupFiles_CopiesOnce()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        await ExecuteAsync($"""
            DELETE FROM governance_body_links;
            UPDATE teams SET "GoogleGroupPrefix" = 'board' WHERE "Id" = '{SystemTeamIds.Board}';
            INSERT INTO google_resources ("Id", "TeamId", "GoogleId", "Name", "Url", "ResourceType", "DrivePermissionLevel",
                "IsActive", "ProvisionedAt", "RestrictInheritedAccess")
            VALUES
                (gen_random_uuid(), '{SystemTeamIds.Board}', 'folder', 'Folder', 'https://drive/folder', 'DriveFolder', 'ContentManager', true, now(), false),
                (gen_random_uuid(), '{SystemTeamIds.Board}', 'group', 'Group', NULL, 'Group', 'Contributor', true, now(), false),
                (gen_random_uuid(), '{SystemTeamIds.Board}', 'unlinked', 'Unlinked', NULL, 'DriveFile', 'Viewer', false, now(), false);
            """);

        (await ApplyAsync("governance.body-links-from-teams")).Should().Be(3, "a body with nothing to copy still gets its row");

        (await ScalarAsync("""SELECT "GoogleGroupPrefix" FROM governance_body_links WHERE "Body" = 'Board'""")).Should().Be("board");
        (await ScalarAsync("""SELECT string_agg("GoogleId" || ':' || "PermissionLevel", ',') FROM governance_body_files"""))
            .Should().Be("folder:ContentManager");
        // Start-up already ran the retired handover once on the fresh database: three entries of its own.
        (await ScalarAsync("""SELECT count(*)::text FROM audit_log_entries WHERE "Action" = 'GovernanceBodyLinksCopied'"""))
            .Should().Be("6");

        await ExecuteAsync($"""UPDATE teams SET "GoogleGroupPrefix" = 'board-2' WHERE "Id" = '{SystemTeamIds.Board}'""");
        (await ApplyAsync("governance.body-links-from-teams")).Should().Be(0, "a stored row is never overwritten");
        (await ScalarAsync("""SELECT "GoogleGroupPrefix" FROM governance_body_links WHERE "Body" = 'Board'""")).Should().Be("board");
    }

    [HumansFact(Timeout = 180000)]
    public async Task RetireHandover_ActiveTeamWithMember_EndsMembership()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        await SeedBoardMemberAsync();

        (await ApplyAsync("teams.retire-governance-bodies")).Should().Be(1);

        (await ScalarAsync($"""SELECT count(*)::text FROM teams WHERE "IsActive" AND "Id" IN ('{SystemTeamIds.Board}', '{SystemTeamIds.Asociados}', '{SystemTeamIds.Colaboradors}')"""))
            .Should().Be("0");
        (await ScalarAsync($"""SELECT count(*)::text FROM team_members WHERE "UserId" = '{Member}' AND "LeftAt" IS NULL"""))
            .Should().Be("0");
        (await ScalarAsync($"""SELECT "Description" FROM audit_log_entries WHERE "Action" = 'TeamMemberRemoved' AND "TargetId" = '{Member}'"""))
            .Should().Be("Membership ended when Board was deactivated");
        (await ApplyAsync("teams.retire-governance-bodies")).Should().Be(0);
    }

    [HumansFact(Timeout = 180000)]
    public async Task RemoveRolesHandover_FilledSlot_DeletesRole()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        await SeedBoardMemberAsync();
        await ExecuteAsync($"""
            INSERT INTO team_role_definitions ("Id", "TeamId", "Name", "Period", "Priorities", "SlotCount", "SortOrder",
                "IsManagement", "IsPublic", "CreatedAt", "UpdatedAt")
            VALUES ('{Role}', '{SystemTeamIds.Board}', 'President', 'YearRound', '', 1, 0, false, true, now(), now());
            INSERT INTO team_role_assignments ("Id", "TeamRoleDefinitionId", "TeamMemberId", "SlotIndex", "AssignedAt", "AssignedByUserId")
            SELECT gen_random_uuid(), '{Role}', m."Id", 0, now(), '{Member}' FROM team_members m WHERE m."UserId" = '{Member}';
            """);

        (await ApplyAsync("teams.remove-governance-body-roles")).Should().Be(2, "one holder unassigned, one role deleted");

        (await ScalarAsync($"""SELECT count(*)::text FROM team_role_definitions WHERE "Id" = '{Role}'""")).Should().Be("0");
        (await ScalarAsync($"""SELECT count(*)::text FROM team_role_assignments WHERE "TeamRoleDefinitionId" = '{Role}'"""))
            .Should().Be("0");
        (await ScalarAsync($"""SELECT "Description" FROM audit_log_entries WHERE "Action" = 'TeamRoleUnassigned' AND "TargetId" = '{Member}'"""))
            .Should().Be("Unassigned from role 'President' in Board before the team was deleted");
        (await ApplyAsync("teams.remove-governance-body-roles")).Should().Be(0);
    }

    private static readonly Guid Role = Guid.NewGuid();

    private Task SeedBoardMemberAsync() => ExecuteAsync($"""
        UPDATE teams SET "IsActive" = true WHERE "Id" = '{SystemTeamIds.Board}';
        DELETE FROM team_role_definitions WHERE "TeamId" = '{SystemTeamIds.Board}';
        INSERT INTO team_members ("Id", "TeamId", "UserId", "Role", "JoinedAt")
        VALUES (gen_random_uuid(), '{SystemTeamIds.Board}', '{Member}', 'Member', now());
        """);

    private async Task<int> ApplyAsync(string key)
    {
        var ct = TestContext.Current.CancellationToken;
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        var migration = scope.ServiceProvider.GetServices<ISectionHandovers>()
            .SelectMany(s => s.Handovers())
            .Single(c => string.Equals(c.Key, key, StringComparison.Ordinal))
            .AsDataMigration();

        var pending = (await migration.Status(scope.ServiceProvider, ct)).Pending;
        var changed = await migration.Apply(scope.ServiceProvider, admin, ct);
        if (pending > 0)
            (await migration.Status(scope.ServiceProvider, ct)).Pending.Should().Be(0, "an applied handover has nothing left");
        return changed;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string;
    }
}
