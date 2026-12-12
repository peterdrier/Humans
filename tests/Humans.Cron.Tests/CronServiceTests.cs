using Humans.Users.Contracts;
using Humans.Base.Authorization;
using Humans.Auth.Contracts;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Humans.Cron.Data;
using Humans.Cron.Domain;
using Humans.Cron.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Cron.Tests;

public sealed class CronServiceTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 2, 12, 0);

    private readonly ICronRepository _repo = Substitute.For<ICronRepository>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();

    private sealed class Job : IRecurringJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Contributor : ISectionJobs
    {
        public IEnumerable<RecurringJobDescriptor> Jobs(IServiceProvider services) =>
            [new("cron-runs-prune", typeof(Job), "50 3 * * *", ""), new("notifications-cleanup", typeof(Job), "30 4 * * *", "")];
    }

    [HumansFact]
    public async Task RunNow_NonAdmin_IsDenied()
    {
        _caller.AsUser(Guid.NewGuid());

        await FluentActions.Awaiting(() => CreateService().RunNowAsync("notifications-cleanup"))
            .Should().ThrowAsync<AccessDeniedException>();
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    private readonly FakeCurrentUserContext _caller = new();
    private readonly ISystemRoleService _roles = Substitute.For<ISystemRoleService>();

    private CronService CreateService()
    {
        var services = new ServiceCollection().AddScoped<Job>().AddScoped(_ => Substitute.For<ICronService>())
            .BuildServiceProvider();
        var runner = new CronRunner(
            services.GetRequiredService<IServiceScopeFactory>(), new TestCallerContext(new HttpContextAccessor()),
            Substitute.For<IHostApplicationLifetime>(),
            new CronSettings(true), NullLogger<CronRunner>.Instance);
        return new CronService(_repo, new CronJobs([new Contributor()], services), runner, _audit, new FakeClock(Now),
            FixedOrgTimeZone.Madrid, _caller, Substitute.For<IUserService>(), _roles);
    }

    private static CronRun Run(string jobId, Instant startedAt) => new()
    {
        Id = Guid.NewGuid(),
        JobId = jobId,
        StartedAt = startedAt,
        Result = CronRunResult.Succeeded,
    };

    [HumansFact]
    public async Task GetMissed_DueSinceLastRun_ReturnsOnlyThatJob()
    {
        _repo.GetLatestPerJobAsync(Arg.Any<CancellationToken>()).Returns([
            Run("cron-runs-prune", Instant.FromUtc(2026, 12, 1, 3, 50)),
            Run("notifications-cleanup", Instant.FromUtc(2026, 12, 2, 4, 30)),
        ]);

        var missed = await CreateService().GetMissedAsync(Now, Xunit.TestContext.Current.CancellationToken);

        missed.Select(j => j.Id).Should().Equal("cron-runs-prune");
    }

    [HumansFact]
    public async Task GetMissed_NeverRun_NotCaughtUp()
    {
        _repo.GetLatestPerJobAsync(Arg.Any<CancellationToken>()).Returns([]);

        var missed = await CreateService().GetMissedAsync(Now, Xunit.TestContext.Current.CancellationToken);

        missed.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Prune_Always_Keeps90Days()
    {
        await CreateService().PruneAsync(Xunit.TestContext.Current.CancellationToken);

        await _repo.Received(1).DeleteStartedBeforeAsync(Now - Duration.FromDays(90), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RunNow_Started_AuditsActor()
    {
        var actor = Guid.NewGuid();
        _caller.AsUser(actor);
        _roles.IsUserAdminAsync(actor, Arg.Any<CancellationToken>()).Returns(true);

        var result = await CreateService().RunNowAsync("notifications-cleanup", Xunit.TestContext.Current.CancellationToken);

        result.Should().Be(RunNowResult.Started);
        await _audit.Received(1).LogAsync(
            CronAuditActions.CronJobRunByHand, "CronRun", Arg.Any<Guid>(), Arg.Any<string>(), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }
}
