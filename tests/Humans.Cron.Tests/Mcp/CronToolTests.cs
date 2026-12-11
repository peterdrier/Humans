using System.Reflection;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Cron.Data;
using Humans.Cron.Domain;
using Humans.Cron.Mcp;
using Humans.Cron.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Cron.Tests.Mcp;

public sealed class CronToolTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 2, 12, 0);

    private readonly ICronRepository _repo = Substitute.For<ICronRepository>();

    private sealed class Job : IRecurringJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Contributor : ISectionJobs
    {
        public IEnumerable<RecurringJobDescriptor> Jobs(IServiceProvider services) =>
        [
            new("cron-runs-prune", typeof(Job), "50 3 * * *", "Prunes."),
            new("notifications-cleanup", typeof(Job), "*/10 * * * *", "Cleans."),
            new("issues-cleanup", typeof(Job), "15 5 * * 1,4", "Tidies."),
        ];
    }

    private CronTool CreateTool()
    {
        var services = new ServiceCollection().AddScoped<Job>().BuildServiceProvider();
        var runner = new CronRunner(
            services.GetRequiredService<IServiceScopeFactory>(), new TestCallerContext(new HttpContextAccessor()),
            Substitute.For<IHostApplicationLifetime>(),
            new CronSettings(true), NullLogger<CronRunner>.Instance);
        var service = new CronService(_repo, new CronJobs([new Contributor()], services), runner,
            Substitute.For<IAuditLogService>(), new FakeClock(Now), FixedOrgTimeZone.Madrid,
            new FakeCurrentUserContext(), Substitute.For<Humans.Users.Contracts.IUserService>(),
            Substitute.For<Humans.Auth.Contracts.ISystemRoleService>());
        return new CronTool(service, FixedOrgTimeZone.Madrid);
    }

    private static CronRun Run(string jobId, Instant startedAt, CronRunResult result) => new()
    {
        Id = Guid.NewGuid(),
        JobId = jobId,
        StartedAt = startedAt,
        FinishedAt = startedAt + Duration.FromSeconds(42),
        Result = result,
    };

    [HumansFact]
    public void Tool_AnyCaller_NeedsBoardOrAdmin() =>
        typeof(CronTool).GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(PolicyNames.BoardOrAdmin);

    [HumansFact]
    public async Task List_FailedThisWeek_CountsPerJob()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        _repo.GetLatestPerJobAsync(Arg.Any<CancellationToken>())
            .Returns([Run("cron-runs-prune", Now - Duration.FromHours(8), CronRunResult.Failed)]);
        _repo.GetFailedSinceAsync(Now - Duration.FromDays(7), Arg.Any<CancellationToken>()).Returns([
            Run("cron-runs-prune", Now - Duration.FromHours(8), CronRunResult.Failed),
            Run("cron-runs-prune", Now - Duration.FromHours(32), CronRunResult.Failed),
        ]);

        var list = await CreateTool().ListAsync(ct);

        var prune = list.Jobs.Single(j => string.Equals(j.Id, "cron-runs-prune", StringComparison.Ordinal));
        prune.Failed7Days.Should().Be(2);
        prune.Result.Should().Be(CronRunResult.Failed);
        prune.TookSec.Should().Be(42);
        list.Jobs.Single(j => string.Equals(j.Id, "issues-cleanup", StringComparison.Ordinal)).Failed7Days.Should().Be(0);
    }

    [HumansFact]
    public async Task List_Schedules_SayWhenInOrgTime()
    {
        _repo.GetLatestPerJobAsync(Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetFailedSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>()).Returns([]);

        var list = await CreateTool().ListAsync(Xunit.TestContext.Current.CancellationToken);

        list.Jobs.ToDictionary(j => j.Id, j => j.When, StringComparer.Ordinal).Should().BeEquivalentTo(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["cron-runs-prune"] = "daily 04:50",
                ["notifications-cleanup"] = "every 10 minutes",
                ["issues-cleanup"] = "Mon,Thu 06:15",
            });
    }

    [HumansFact]
    public async Task Get_FailedOnly_ReturnsThatJobsFailures()
    {
        _repo.GetRunsAsync("cron-runs-prune", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([Run("cron-runs-prune", Now - Duration.FromHours(8), CronRunResult.Succeeded)]);
        _repo.GetFailedSinceAsync(Now - Duration.FromDays(90), Arg.Any<CancellationToken>()).Returns([
            Run("cron-runs-prune", Now - Duration.FromDays(40), CronRunResult.Failed),
            Run("issues-cleanup", Now - Duration.FromDays(2), CronRunResult.Failed),
        ]);

        var job = await CreateTool().GetAsync("cron-runs-prune", failedOnly: true, ct: Xunit.TestContext.Current.CancellationToken);

        job!.Runs.Should().ContainSingle().Which.Result.Should().Be(CronRunResult.Failed);
        job.Description.Should().Be("Prunes.");
    }

    [HumansFact]
    public async Task Get_UnknownJob_ReturnsNull() =>
        (await CreateTool().GetAsync("nope", ct: Xunit.TestContext.Current.CancellationToken)).Should().BeNull();
}
