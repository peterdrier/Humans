using Humans.Users.Services;
using AwesomeAssertions;
using Humans.Base.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NSubstitute;

namespace Humans.Users.Tests.Contributions;

/// <summary>
/// Each status must list exactly what its apply will fix (or <c>done</c> never arrives), and each
/// apply must carry the acting admin and be a no-op once nothing is pending.
/// </summary>
public class SectionBackfillsTests
{
    private readonly IAccountMergeService _merges = Substitute.For<IAccountMergeService>();
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly IServiceProvider _services;

    public SectionBackfillsTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_merges);
        _services = services.BuildServiceProvider();
    }

    private static Backfill Migration(string key) =>
        ((ISectionBackfills)new Section()).Backfills().Single(m => string.Equals(m.Key, key, StringComparison.Ordinal));

    [HumansFact]
    public void Migrations_Registered_HaveUniqueUsersKeys()
    {
        var migrations = ((ISectionBackfills)new Section()).Backfills().ToList();

        migrations.Select(m => m.Key).Should().BeEquivalentTo(
        [
            Section.LeftoverMergeRequestsKey,
        ]);
        migrations.Should().OnlyContain(m => string.Equals(m.Section, "Users", StringComparison.Ordinal) && m.Key.StartsWith("users.", StringComparison.Ordinal));
        migrations.Should().OnlyContain(m => !string.IsNullOrWhiteSpace(m.Title) && !string.IsNullOrWhiteSpace(m.Retires));
    }

    [HumansFact]
    public async Task LeftoverMergeRequests_Dismiss_PassesActor()
    {
        var asked = new AccountMergeUserSnapshot(Guid.NewGuid());
        var holder = new AccountMergeUserSnapshot(Guid.NewGuid());
        var request = new AccountMergeRequestSnapshot(Guid.NewGuid(), "shared@x.com", asked, holder,
            Instant.FromUtc(2026, 1, 1, 0, 0));
        _merges.GetPendingRequestsAsync(Arg.Any<CancellationToken>()).Returns([request]);
        _merges.RejectAsync(request.Id, _actorId, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new AccountMergeResult());
        var migration = Migration(Section.LeftoverMergeRequestsKey);

        var status = await migration.Status(_services, CancellationToken.None);
        status.PendingRows.Should().ContainSingle()
            .Which.Take(3).Should().Equal("shared@x.com", asked.Id.ToString(), holder.Id.ToString());

        (await migration.Apply(_services, _actorId, CancellationToken.None)).Should().Be(1);
        await _merges.Received(1).RejectAsync(request.Id, _actorId, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }
}
