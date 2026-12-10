using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Cron.Domain;
using Humans.Cron.Services;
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

    private sealed class FailingJob : IRecurringJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("contains someone@example.org");
    }

    private sealed class WaitingJob(CronRunnerTests test) : IRecurringJob
    {
        public async Task ExecuteAsync(CancellationToken cancellationToken = default) => await test._release.Task.WaitAsync(cancellationToken);
    }

    private (CronRunner Runner, CronJob Job) Create<TJob>() where TJob : class, IRecurringJob
    {
        var services = new ServiceCollection()
            .AddScoped(_ => _cron)
            .AddScoped<TJob>()
            .AddSingleton(this)
            .BuildServiceProvider();
        var runner = new CronRunner(
            services.GetRequiredService<IServiceScopeFactory>(), _lifetime, new CronSettings(true),
            NullLogger<CronRunner>.Instance);
        var id = "notifications-cleanup";
        return (runner, CronJobs.Describe("Test", new RecurringJobDescriptor(id, typeof(TJob), "30 4 * * *", "")));
    }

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
    public async Task TryStart_GivenWork_RunsItBehindTheJobLock()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var (runner, job) = Create<FailingJob>();
        var ran = false;

        runner.TryStart(job, CronRunTrigger.RunNow, async (_, token) =>
            {
                ran = true;
                await _release.Task.WaitAsync(token);
            })
            .Should().NotBeNull();
        runner.TryStart(job, CronRunTrigger.RunNow).Should().BeNull();
        _release.SetResult();
        await runner.WaitForRunsAsync(ct);

        ran.Should().BeTrue();
        await _cron.Received(1).FinishRunAsync(
            Arg.Any<Guid>(), CronRunResult.Succeeded, null, Arg.Any<CancellationToken>());
    }
}
