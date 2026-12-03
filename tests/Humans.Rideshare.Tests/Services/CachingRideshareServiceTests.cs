using AwesomeAssertions;
using Humans.Rideshare.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Rideshare.Tests.Services;

/// <summary>
/// <see cref="CachingRideshareService"/> over a substitute keyed inner service: the
/// per-year snapshot is served from cache until any write or erasure clears it.
/// </summary>
public sealed class CachingRideshareServiceTests
{
    private static readonly LocalDate July3 = new(2026, 7, 3);
    private static readonly Guid Event2026 = Guid.NewGuid();
    private static readonly Guid Event2027 = Guid.NewGuid();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IRideshareService _inner = Substitute.For<IRideshareService>();
    private readonly CachingRideshareService _service;

    public CachingRideshareServiceTests()
    {
        _inner.GetSnapshotAsync(Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(new RideshareSnapshot(call.Arg<Guid?>(), "Event", null, [], [], [])));

        var services = new ServiceCollection();
        services.AddKeyedScoped<IRideshareService>(CachingRideshareService.InnerServiceKey, (_, _) => _inner);
        var provider = services.BuildServiceProvider();

        _service = new CachingRideshareService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CachingRideshareService>.Instance);
    }

    [HumansFact]
    public async Task GetSnapshot_SecondRead_IsFromCache()
    {
        var first = await _service.GetSnapshotAsync(Event2026, Ct);
        var second = await _service.GetSnapshotAsync(Event2026, Ct);

        second.Should().BeSameAs(first);
        await _inner.Received(1).GetSnapshotAsync(Event2026, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetSnapshot_LoadStartedBeforeWrite_DoesNotRepopulateCache()
    {
        var old = new RideshareSnapshot(Event2026, "Event", null, [], [], []);
        var current = new RideshareSnapshot(Event2026, "Event", null, [], [], []);
        var pending = new TaskCompletionSource<RideshareSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        _inner.GetSnapshotAsync(Event2026, Ct).Returns(pending.Task, Task.FromResult(current));
        var read = _service.GetSnapshotAsync(Event2026, Ct);

        await _service.CancelOfferAsync(Guid.NewGuid(), Guid.NewGuid(), Ct);

        pending.SetResult(old);
        (await read).Should().BeSameAs(old);
        (await _service.GetSnapshotAsync(Event2026, Ct)).Should().BeSameAs(current);
        await _inner.Received(2).GetSnapshotAsync(Event2026, Ct);
    }

    [HumansFact]
    public async Task GetSnapshot_CachesEachYearSeparately()
    {
        (await _service.GetSnapshotAsync(Event2026, Ct)).EventSettingsId.Should().Be(Event2026);
        (await _service.GetSnapshotAsync(Event2027, Ct)).EventSettingsId.Should().Be(Event2027);
        await _service.GetSnapshotAsync(Event2026, Ct);

        await _inner.Received(1).GetSnapshotAsync(Event2026, Arg.Any<CancellationToken>());
        await _inner.Received(1).GetSnapshotAsync(Event2027, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SaveSettings_Succeeds_ClearsCache()
    {
        var settings = new SettingsSave("Elsewhere", 43.2, -2.4, July3, July3, July3, July3);
        var before = await _service.GetSnapshotAsync(Event2026, Ct);

        await _service.SaveSettingsAsync(Event2026, settings, Guid.NewGuid(), Ct);

        (await _service.GetSnapshotAsync(Event2026, Ct)).Should().NotBeSameAs(before);
        await _inner.Received(2).GetSnapshotAsync(Event2026, Ct);
    }

    [HumansFact]
    public async Task EraseForUser_Forwarded_ClearsCache()
    {
        var userId = Guid.NewGuid();
        await _service.GetSnapshotAsync(Event2026, Ct);

        await _service.EraseForUserAsync(userId, Ct);
        await _service.GetSnapshotAsync(Event2026, Ct);

        await _inner.Received(1).EraseForUserAsync(userId, Arg.Any<CancellationToken>());
        await _inner.Received(2).GetSnapshotAsync(Event2026, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SaveSettings_Fails_EvictsSnapshots(bool cancelled) =>
        CheckFailedWriteAsync(cancelled, failure =>
        {
            var actor = Guid.NewGuid();
            var settings = new SettingsSave("Elsewhere", 43.2, -2.4, July3, July3, July3, July3);
            _inner.SaveSettingsAsync(Event2026, settings, actor, Ct).Returns(Task.FromException<RideshareMutationResult>(failure));
            return () => _service.SaveSettingsAsync(Event2026, settings, actor, Ct);
        });

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EraseForUser_Fails_EvictsSnapshots(bool cancelled) =>
        CheckFailedWriteAsync(cancelled, failure =>
        {
            var actor = Guid.NewGuid();
            _inner.EraseForUserAsync(actor, Ct).Returns(Task.FromException(failure));
            return () => _service.EraseForUserAsync(actor, Ct);
        });

    private async Task CheckFailedWriteAsync(bool cancelled, Func<Exception, Func<Task>> prepare)
    {
        Exception failure = cancelled
            ? new OperationCanceledException(Ct)
            : new InvalidOperationException("Post-write dependency failed");
        var write = prepare(failure);

        var before = await _service.GetSnapshotAsync(Event2026, Ct);
        var otherYear = await _service.GetSnapshotAsync(Event2027, Ct);
        (await write.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);

        (await _service.GetSnapshotAsync(Event2026, Ct)).Should().NotBeSameAs(before);
        (await _service.GetSnapshotAsync(Event2027, Ct)).Should().NotBeSameAs(otherYear);
        await _inner.Received(2).GetSnapshotAsync(Event2026, Ct);
        await _inner.Received(2).GetSnapshotAsync(Event2027, Ct);
    }

    [HumansFact]
    public async Task GetSnapshot_WithNoEvent_IsNotCached()
    {
        await _service.GetSnapshotAsync(null, Ct);
        await _service.GetSnapshotAsync(null, Ct);

        await _inner.Received(2).GetSnapshotAsync(null, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AnEventSettingsChange_ClearsTheSnapshots()
    {
        await _service.GetSnapshotAsync(Event2026, Ct);

        _service.EventSettingsChanged(Event2027);
        await _service.GetSnapshotAsync(Event2026, Ct);

        await _inner.Received(2).GetSnapshotAsync(Event2026, Arg.Any<CancellationToken>());
    }
}
