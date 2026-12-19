using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Integration.Tests.Infrastructure;
using Humans.Users.Contracts;
using Humans.Users.Data;
using Humans.Users.Domain;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using Xunit;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// The leftover-merge-requests handover against the real tables, run the way the Apply button runs it. Start-up runs
/// the same statement on other deployments once it is retired.
/// </summary>
public class LeftoverMergeRequestsHandoverTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Key = "users.leftover-merge-requests";

    private static readonly Instant Asked = Instant.FromUtc(2026, 1, 1, 0, 0);

    [HumansFact(Timeout = 180000)]
    public async Task Apply_PendingRequest_DismissesIt()
    {
        var target = await SeedUserAsync();
        var source = await SeedUserAsync();
        var pendingEmail = await SeedEmailAsync(target);
        var rejectedEmail = await SeedEmailAsync(target);
        var pending = await SeedRequestAsync(target, source, pendingEmail, AccountMergeRequestStatus.Pending);
        var rejected = await SeedRequestAsync(target, source, rejectedEmail, AccountMergeRequestStatus.Rejected);

        var listed = await PendingAddressesAsync();
        listed.Should().Contain($"{pendingEmail:N}@example.org").And.NotContain($"{rejectedEmail:N}@example.org");

        (await ApplyAsync()).Should().BeGreaterThanOrEqualTo(1);

        (await ScalarAsync($"""SELECT count(*) FROM user_emails WHERE "Id" = '{pendingEmail}'""")).Should().Be("0");
        (await ScalarAsync($"""
            SELECT "Status" || '|' || coalesce("ResolvedByUserId"::text, 'none') || '|' || ("ResolvedAt" IS NOT NULL)
                || '|' || "AdminNotes"
            FROM user_account_merge_requests WHERE "Id" = '{pending}'
            """)).Should().Be("Rejected|none|true|Dismissed: merges are self-service now.");
        (await ScalarAsync($"""
            SELECT "Description" || '|' || "TargetId"
            FROM audit_log_entries WHERE "Action" = 'AccountMergeRejected' AND "SubjectId" = '{pending}'
            """)).Should().Be(
                $"Rejected merge request for email {pendingEmail:N}@example.org (target: {target}, source: {source})|{target}");

        (await ScalarAsync($"""SELECT count(*) FROM user_emails WHERE "Id" = '{rejectedEmail}'""")).Should().Be("1");
        (await ScalarAsync($"""SELECT "AdminNotes" FROM user_account_merge_requests WHERE "Id" = '{rejected}'"""))
            .Should().Be("seeded");
        (await PendingAddressesAsync()).Should().BeEmpty();
        (await ApplyAsync()).Should().Be(0);
    }

    private async Task<Guid> SeedUserAsync()
    {
        var id = Guid.NewGuid();
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
        db.Users.Add(new User
        {
            Id = id,
            UserName = $"merge-{id:N}@example.org",
            Email = $"merge-{id:N}@example.org",
            BurnerName = "Seeded",
            CreatedAt = Asked,
            State = UserState.Active,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    private async Task<Guid> SeedEmailAsync(Guid userId)
    {
        var id = Guid.NewGuid();
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
        db.UserEmails.Add(new UserEmail
        {
            Id = id,
            UserId = userId,
            Email = $"{id:N}@example.org",
            IsVerified = false,
            CreatedAt = Asked,
            UpdatedAt = Asked,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    private async Task<Guid> SeedRequestAsync(Guid target, Guid source, Guid emailId, AccountMergeRequestStatus status)
    {
        var id = Guid.NewGuid();
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
        db.AccountMergeRequests.Add(new AccountMergeRequest
        {
            Id = id,
            TargetUserId = target,
            SourceUserId = source,
            Email = $"{emailId:N}@example.org",
            PendingEmailId = emailId,
            Status = status,
            CreatedAt = Asked,
            AdminNotes = status == AccountMergeRequestStatus.Pending ? null : "seeded",
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    private Backfill Migration(IServiceProvider services) => services.GetServices<ISectionHandovers>()
        .SelectMany(s => s.Handovers())
        .Single(h => string.Equals(h.Key, Key, StringComparison.Ordinal))
        .AsBackfill();

    private async Task<IReadOnlyList<string>> PendingAddressesAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var status = await Migration(scope.ServiceProvider).Status(scope.ServiceProvider, TestContext.Current.CancellationToken);
        return [.. status.PendingRows.Select(r => r[0])];
    }

    private async Task<int> ApplyAsync()
    {
        var admin = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        using var scope = Factory.Services.CreateScope();
        return await Migration(scope.ServiceProvider).Apply(scope.ServiceProvider, admin, TestContext.Current.CancellationToken);
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var command = Factory.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        return (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))?.ToString();
    }
}
