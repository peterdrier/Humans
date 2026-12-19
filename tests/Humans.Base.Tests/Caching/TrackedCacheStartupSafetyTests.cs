using AwesomeAssertions;
using Humans.Base.Caching;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Base.Tests.Caching;

public class TrackedCacheStartupSafetyTests
{
    [HumansFact]
    public async Task StartAsync_WarmupThrows_LogsWarning()
    {
        var logger = Substitute.For<ILogger>();
        var sut = new ThrowingCache("test-cache", warmOnStartup: true, logger);

        var act = async () => await ((IHostedService)sut).StartAsync(CancellationToken.None);

        await act.Should().NotThrowAsync(
            "no-startup-guards HARD RULE — the host MUST boot even when warmup fails");

        sut.WarmAttempts.Should().Be(1);

        logger.Received().Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            Arg.Is<Exception?>(e => e == null),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [HumansFact]
    public async Task StartAsync_Completed_NextReadRetriesWarm()
    {
        var sut = new ThrowingCache("test-cache", warmOnStartup: true);

        await ((IHostedService)sut).StartAsync(CancellationToken.None);
        sut.WarmAttempts.Should().Be(1, "first attempt failed during startup");

        sut.ShouldThrow = false;
        await sut.WarmFromOutsideAsync(CancellationToken.None);

        sut.WarmAttempts.Should().Be(2, "subsequent read must re-trigger warm");
        sut.IsWarmedUp.Should().BeTrue("recovery warm succeeded");
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task StartAsync_TokenCanceled_ThrowsCanceled(bool loaderThrows)
    {
        using var cts = new CancellationTokenSource();
        var sut = new CancellingCache("test-cache", warmOnStartup: true, cts, loaderThrows);

        var act = async () => await ((IHostedService)sut).StartAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>(
            "shutdown during startup must propagate, not be swallowed");
        sut.AsReadOnlyDictionary.Should().BeEmpty();
        sut.IsWarmedUp.Should().BeFalse();
    }

    [HumansFact]
    public async Task Warmup_Failed_DiscardsPartialRows()
    {
        var sut = new ThrowingCache("partial-warm", warmOnStartup: true);
        Func<Task> warm = () => sut.WarmFromOutsideAsync(CancellationToken.None);

        await warm.Should().ThrowAsync<InvalidOperationException>().WithMessage("*simulated DB unavailable*");
        sut.AsReadOnlyDictionary.Should().BeEmpty();
        sut.IsWarmedUp.Should().BeFalse();
        sut.Source.Clear();
        sut.Source.Add(Guid.NewGuid(), "current row");
        sut.ShouldThrow = false;

        await warm();

        sut.AsReadOnlyDictionary.Should().BeEquivalentTo(sut.Source);
        sut.IsWarmedUp.Should().BeTrue();
    }

    [HumansFact]
    public async Task StartAsync_WarmOnStartupOff_DoesNothing()
    {
        var sut = new ThrowingCache("test-cache", warmOnStartup: false);

        await ((IHostedService)sut).StartAsync(CancellationToken.None);

        sut.WarmAttempts.Should().Be(0);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task Warmup_OverlappingRefresh_ReloadsCurrentSnapshot(bool afterPublication) =>
        AssertWarmupReloadsAsync(afterPublication, sut => sut.Replace(1, "fresh"));

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task Warmup_OverlappingDelete_ReloadsCurrentSnapshot(bool afterPublication) =>
        AssertWarmupReloadsAsync(afterPublication, sut => { sut.Source.Remove(1); sut.DeleteKey(1); });

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task Warmup_OverlappingInvalidate_ReloadsCurrentSnapshot(bool afterPublication) =>
        AssertWarmupReloadsAsync(afterPublication, sut => sut.Invalidate(1));

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public Task Warmup_OverlappingClear_ReloadsCurrentSnapshot(bool afterPublication) =>
        AssertWarmupReloadsAsync(afterPublication, sut => sut.Clear());

    private static async Task AssertWarmupReloadsAsync(bool afterPublication, Action<PausedWarmCache> mutate)
    {
        var sut = new PausedWarmCache(afterPublication);
        var warm = sut.WarmAsync(CancellationToken.None);
        await sut.Paused.Task.WaitAsync(Xunit.TestContext.Current.CancellationToken);
        sut.Source[1] = "fresh";
        mutate(sut);
        sut.Resume.SetResult();

        await warm;

        sut.AsReadOnlyDictionary.Should().BeEquivalentTo(sut.Source);
        sut.IsWarmedUp.Should().BeTrue();
        sut.WarmAttempts.Should().Be(2);
    }

    private sealed class PausedWarmCache(bool afterPublication)
        : TrackedCache<int, string>("paused-warm", true, NullLogger.Instance)
    {
        public Dictionary<int, string> Source { get; } = new() { [1] = "old", [2] = "unchanged" };
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int WarmAttempts { get; private set; }
        public Task WarmAsync(CancellationToken ct) => EnsureWarmedAsync(ct);

        protected override async Task WarmAllAsync(Action<int, string> publish, CancellationToken ct)
        {
            var rows = Source.ToArray();
            var first = ++WarmAttempts == 1;
            if (first && !afterPublication) await PauseAsync(ct);
            foreach (var (key, value) in rows) publish(key, value);
            if (first && afterPublication) await PauseAsync(ct);
        }

        private async Task PauseAsync(CancellationToken ct)
        {
            Paused.SetResult();
            await Resume.Task.WaitAsync(ct);
        }
    }

    private sealed class ThrowingCache(string name, bool warmOnStartup, ILogger? logger = null)
        : TrackedCache<Guid, string>(name, warmOnStartup, logger ?? NullLogger.Instance)
    {
        public Dictionary<Guid, string> Source { get; } = new() { [Guid.NewGuid()] = "partial row" };
        public int WarmAttempts;
        public bool ShouldThrow = true;

        public Task WarmFromOutsideAsync(CancellationToken ct) => EnsureWarmedAsync(ct);

        protected override Task WarmAllAsync(Action<Guid, string> publish, CancellationToken ct)
        {
            Interlocked.Increment(ref WarmAttempts);
            foreach (var (key, value) in Source) publish(key, value);
            if (ShouldThrow)
                throw new InvalidOperationException("simulated DB unavailable");
            return Task.CompletedTask;
        }
    }

    private sealed class CancellingCache(string name, bool warmOnStartup, CancellationTokenSource cts, bool loaderThrows)
        : TrackedCache<Guid, string>(name, warmOnStartup, NullLogger.Instance)
    {
        protected override async Task WarmAllAsync(Action<Guid, string> publish, CancellationToken ct)
        {
            publish(Guid.NewGuid(), "partial row");
            await cts.CancelAsync();
            if (loaderThrows) ct.ThrowIfCancellationRequested();
        }
    }
}
