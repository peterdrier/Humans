using AwesomeAssertions;
using Humans.Base.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Humans.Base.Tests.Caching;

public class TrackedCacheReplacementTests
{
    public enum ConcurrentMutation { Replace, Reload, Delete, OtherKey }

    [HumansFact]
    public async Task DeleteKey_ConfirmedDeletion_KeepsCacheWarm()
    {
        var sut = new ReplacementCache(warmOnStartup: true) { SourceValue = "old" };
        await sut.WarmAsync(CancellationToken.None);

        sut.DeleteKey(1).Should().BeTrue();

        sut.IsWarmedUp.Should().BeTrue();
        sut.ContainsKey(1).Should().BeFalse();
        sut.KeyRemovals.Should().Be(1);
    }

    [HumansTheory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task Invalidate_WarmCache_RequiresReloadOnlyAfterRemoval(int key, bool removed)
    {
        var sut = new ReplacementCache(warmOnStartup: true) { SourceValue = "old" };
        await sut.WarmAsync(CancellationToken.None);
        var generation = sut.Generation;

        sut.Invalidate(key).Should().Be(removed);

        sut.IsWarmedUp.Should().Be(!removed);
        sut.Generation.Should().BeGreaterThan(generation);
        sut.KeyRemovals.Should().Be(removed ? 1 : 0);
    }

    [HumansTheory]
    [InlineData(ConcurrentMutation.Replace, true)]
    [InlineData(ConcurrentMutation.Replace, false)]
    [InlineData(ConcurrentMutation.Reload, true)]
    [InlineData(ConcurrentMutation.Reload, false)]
    [InlineData(ConcurrentMutation.Delete, true)]
    [InlineData(ConcurrentMutation.Delete, false)]
    [InlineData(ConcurrentMutation.OtherKey, true)]
    [InlineData(ConcurrentMutation.OtherKey, false)]
    public async Task DelayedReplacement_DoesNotPublishAcrossANewerMutation(ConcurrentMutation mutation, bool warmOnStartup)
    {
        var sut = new ReplacementCache(warmOnStartup) { SourceValue = "before" };
        await sut.WarmAsync(CancellationToken.None);
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        sut.PendingLoad = pending.Task;
        var replacement = sut.ReplaceAsync(1);
        sut.PendingLoad = null;
        sut.SourceValue = mutation == ConcurrentMutation.Delete ? null : "current";
        switch (mutation)
        {
            case ConcurrentMutation.Replace: sut.Replace(1, "current"); break;
            case ConcurrentMutation.Reload: await sut.ReplaceAsync(1); break;
            case ConcurrentMutation.Delete: sut.DeleteKey(1); break;
            case ConcurrentMutation.OtherKey: sut.Set(2, "other"); break;
        }
        pending.SetResult("before");
        (await replacement).Should().Be("before");

        if (warmOnStartup)
        {
            await sut.WarmAsync(CancellationToken.None);
            if (mutation == ConcurrentMutation.Delete) sut.ContainsKey(1).Should().BeFalse();
            else sut.AsReadOnlyDictionary[1].Should().Be("current");
        }
        (await sut.GetAsync(1)).Should().Be(sut.SourceValue);
        if (mutation == ConcurrentMutation.OtherKey) sut.AsReadOnlyDictionary[2].Should().Be("other");
    }

    [HumansFact]
    public async Task DelayedNullReplacement_NewerRow_StaysVisible()
    {
        var sut = new ReplacementCache(warmOnStartup: true) { SourceValue = "current" };
        await sut.WarmAsync(CancellationToken.None);
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        sut.PendingLoad = pending.Task;
        var replacement = sut.ReplaceAsync(1);
        sut.Replace(1, "current");
        pending.SetResult(null);
        await replacement;

        await sut.WarmAsync(CancellationToken.None);
        sut.Values.Should().ContainSingle().Which.Should().Be("current");
    }

    [HumansTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task FailedReplacement_StaleValue_IsDiscarded(bool warmOnStartup, bool previouslyCached)
    {
        var sut = new ReplacementCache(warmOnStartup);
        await sut.WarmAsync(CancellationToken.None);
        if (previouslyCached) sut.Set(1, "old");
        sut.SourceValue = "committed";
        sut.LoadFailure = new InvalidOperationException("reload unavailable");

        var replace = () => sut.ReplaceAsync(1);
        await replace.Should().ThrowAsync<InvalidOperationException>().WithMessage("reload unavailable");

        sut.ContainsKey(1).Should().BeFalse();
        if (warmOnStartup) sut.IsWarmedUp.Should().BeFalse();
        sut.LoadFailure = null;
        if (warmOnStartup)
        {
            await sut.WarmAsync(CancellationToken.None);
            sut.Values.Should().ContainSingle().Which.Should().Be("committed");
        }
        else
        {
            (await sut.GetAsync(1)).Should().Be("committed");
        }
    }

    [HumansFact]
    public async Task CancelledReplacement_StaleValue_IsInvalidated()
    {
        var sut = new ReplacementCache(warmOnStartup: true);
        await sut.WarmAsync(CancellationToken.None);
        sut.Set(1, "old");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var replace = () => sut.ReplaceAsync(1, cancellation.Token);
        var failure = await replace.Should().ThrowAsync<OperationCanceledException>();

        failure.Which.CancellationToken.Should().Be(cancellation.Token);
        sut.ContainsKey(1).Should().BeFalse();
        sut.IsWarmedUp.Should().BeFalse();
    }

    [HumansTheory]
    [InlineData(true, "stale")]
    [InlineData(true, null)]
    [InlineData(false, "stale")]
    [InlineData(false, null)]
    public async Task CancelledReplacementAfterLoad_Loaded_EvictsEntry(bool warmOnStartup, string? value)
    {
        using var cancellation = new CancellationTokenSource();
        var sut = new ReplacementCache(warmOnStartup) { SourceValue = "old" };
        await sut.WarmAsync(CancellationToken.None);
        sut.Set(1, "old");
        sut.SourceValue = value;
        sut.CancelDuringLoad = cancellation;

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.ReplaceAsync(1, cancellation.Token));

        failure.CancellationToken.Should().Be(cancellation.Token);
        sut.ContainsKey(1).Should().BeFalse();
        if (warmOnStartup) sut.IsWarmedUp.Should().BeFalse();
        sut.CancelDuringLoad = null;
        sut.SourceValue = "fresh";
        if (warmOnStartup) await sut.WarmAsync(CancellationToken.None);
        (await sut.GetAsync(1)).Should().Be("fresh");
    }

    [HumansFact]
    public Task DelayedMiss_AfterInvalidate_KeepsFreshValue() => AssertDelayedMissLosesAsync(sut => { sut.Invalidate(1); return Task.CompletedTask; });

    [HumansFact]
    public Task DelayedMiss_AfterDelete_KeepsFreshValue() => AssertDelayedMissLosesAsync(sut => { sut.DeleteKey(1); return Task.CompletedTask; });

    [HumansFact]
    public Task DelayedMiss_AfterClear_KeepsFreshValue() => AssertDelayedMissLosesAsync(sut => { sut.Clear(); return Task.CompletedTask; });

    [HumansFact]
    public Task DelayedMiss_AfterReplace_KeepsFreshValue() => AssertDelayedMissLosesAsync(sut => { sut.Replace(1, "fresh"); return Task.CompletedTask; });

    [HumansFact]
    public Task DelayedMiss_AfterReload_KeepsFreshValue() => AssertDelayedMissLosesAsync(sut => sut.ReplaceAsync(1));

    private static async Task AssertDelayedMissLosesAsync(Func<ReplacementCache, Task> mutate)
    {
        var sut = new ReplacementCache(warmOnStartup: false) { SourceValue = "fresh" };
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        sut.PendingLoad = pending.Task;
        var read = sut.GetAsync(1).AsTask();
        sut.PendingLoad = null;

        await mutate(sut);
        pending.SetResult("old");
        (await read).Should().Be("old");

        (await sut.GetAsync(1)).Should().Be("fresh");
    }

    [HumansFact]
    public void BulkPublication_InterveningMutation_StopsPublishing()
    {
        var sut = new ReplacementCache(warmOnStartup: false);
        var publish = sut.BeginLoad();
        publish(1, "old-one");
        publish(2, "old-two");
        sut.Replace(1, "fresh");
        publish(3, "stale-three");

        sut.AsReadOnlyDictionary.Should().BeEquivalentTo(new Dictionary<int, string>
        {
            [1] = "fresh",
            [2] = "old-two",
        });
    }

    private sealed class ReplacementCache(bool warmOnStartup)
        : TrackedCache<int, string>("replacement-test", warmOnStartup, NullLogger.Instance)
    {
        public string? SourceValue { get; set; }
        public Exception? LoadFailure { get; set; }
        public Task<string?>? PendingLoad { get; set; }
        public CancellationTokenSource? CancelDuringLoad { get; set; }

        public Task WarmAsync(CancellationToken ct) => EnsureWarmedAsync(ct);

        public Action<int, string> BeginLoad() => CreateLoadPublisher();

        protected override Task WarmAllAsync(Action<int, string> publish, CancellationToken ct)
        {
            if (SourceValue is not null) publish(1, SourceValue);
            return Task.CompletedTask;
        }

        protected override ValueTask<string?> LoadRowAsync(int key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (LoadFailure is not null) throw LoadFailure;
            CancelDuringLoad?.Cancel();
            return PendingLoad is { } pending
                ? new ValueTask<string?>(pending)
                : ValueTask.FromResult(SourceValue);
        }
    }
}
