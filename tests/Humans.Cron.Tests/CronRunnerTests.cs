using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Humans.Cron.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Cron.Tests;

public sealed class CronRunnerTests
{
    private readonly ICronService _cron = Substitute.For<ICronService>();
    private readonly IHostApplicationLifetime _lifetime = Substitute.For<IHostApplicationLifetime>();
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HttpContextAccessor _http = new();
    private readonly TestCallerContext _caller;

    public CronRunnerTests() => _caller = new TestCallerContext(_http);

    /// <summary>What the caller context said while the job ran.</summary>
    private sealed class RecordingJob(CronRunnerTests test) : IRecurringJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken = default)
        {
            test.Seen = (test._caller.UserId, test._caller.SystemName, test._http.HttpContext);
            return Task.CompletedTask;
        }
    }

    private (Guid? UserId, string? SystemName, HttpContext? Request) Seen { get; set; }

    private sealed class FailingJob : IRecurringJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("contains someone@example.org");
    }

    private sealed class WaitingJob(CronRunnerTests test) : IRecurringJob
    {
        public async Task ExecuteAsync(CancellationToken cancellationToken = default) =>
            await test._release.Task.WaitAsync(cancellationToken);
    }

    private (CronRunner Runner, CronJob Job) Create<TJob>() where TJob : class, IRecurringJob
    {
        var services = new ServiceCollection()
            .AddScoped(_ => _cron)
            .AddScoped<TJob>()
            .AddSingleton(this)
            .BuildServiceProvider();
        var runner = new CronRunner(
            services.GetRequiredService<IServiceScopeFactory>(), _caller, _lifetime, new CronSettings(true),
            NullLogger<CronRunner>.Instance);
        var id = "notifications-cleanup";
        return (runner, CronJobs.Describe("Test", new RecurringJobDescriptor(id, typeof(TJob), "30 4 * * *", "")));
    }

    [HumansFact]
    public async Task TryStart_FromAdminRequest_RunsAsSystem()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var (runner, job) = Create<RecordingJob>();
        _http.HttpContext = AdminRequest();

        runner.TryStart(job, CronRunTrigger.RunNow).Should().NotBeNull();
        await runner.WaitForRunsAsync(ct);

        Seen.UserId.Should().BeNull();
        Seen.SystemName.Should().Be(nameof(RecordingJob));
        Seen.Request.Should().BeNull();
    }

    [HumansFact]
    public async Task Queue_FromAdminRequest_RunsAsSystem()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var (runner, job) = Create<RecordingJob>();
        _http.HttpContext = AdminRequest();

        runner.Queue(job, TimeSpan.Zero, (s, c) => s.GetRequiredService<RecordingJob>().ExecuteAsync(c));
        await runner.WaitForRunsAsync(ct);

        Seen.UserId.Should().BeNull();
        Seen.SystemName.Should().Be(nameof(RecordingJob));
        Seen.Request.Should().BeNull();
    }

    private static DefaultHttpContext AdminRequest() => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "Test")),
    };

    [HumansFact]
    public async Task TryStart_JobThrows_RecordsFailedWithTypeOnly()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var (runner, job) = Create<FailingJob>();

        runner.TryStart(job, CronRunTrigger.RunNow).Should().NotBeNull();
        await runner.WaitForRunsAsync(ct);

        await _cron.Received(1).FinishRunAsync(
            Arg.Any<Guid>(), CronRunResult.Failed, nameof(InvalidOperationException), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task TryStart_StillRunning_RecordsSkippedTick()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var (runner, job) = Create<WaitingJob>();

        runner.TryStart(job, CronRunTrigger.Schedule).Should().NotBeNull();
        runner.TryStart(job, CronRunTrigger.Schedule).Should().BeNull();
        _release.SetResult();
        await runner.WaitForRunsAsync(ct);

        await _cron.Received(1).RecordSkippedAsync(job.Id, Arg.Any<CancellationToken>());
        await _cron.Received(1).FinishRunAsync(
            Arg.Any<Guid>(), CronRunResult.Succeeded, null, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Queue_JobBusy_RunsAfterIt()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var (runner, job) = Create<WaitingJob>();
        var ran = false;

        runner.TryStart(job, CronRunTrigger.Schedule).Should().NotBeNull();
        runner.Queue(job, TimeSpan.Zero, (_, _) => { ran = true; return Task.CompletedTask; });
        ran.Should().BeFalse();
        _release.SetResult();
        await runner.WaitForRunsAsync(ct);

        ran.Should().BeTrue();
        await _cron.Received(2).FinishRunAsync(
            Arg.Any<Guid>(), CronRunResult.Succeeded, null, Arg.Any<CancellationToken>());
    }
}
