using Humans.Google.Services;
using Humans.Google.Contracts;
using Humans.Google.Jobs;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Google.Tests;

public class GoogleResourceReconciliationJobTests : IDisposable
{
    private readonly IGoogleSyncManagement _googleSyncService;
    private readonly IGoogleGroupSync _googleGroupSync;
    private readonly IGoogleDriveSync _googleDriveSync;
    private readonly IGoogleDriveActivityClient _googleClient;
    private readonly FakeClock _clock;
    private readonly GoogleResourceReconciliationJob _job;

    public GoogleResourceReconciliationJobTests()
    {
        _googleSyncService = Substitute.For<IGoogleSyncManagement>();
        _googleGroupSync = Substitute.For<IGoogleGroupSync>();
        _googleDriveSync = Substitute.For<IGoogleDriveSync>();
        _googleClient = Substitute.For<IGoogleDriveActivityClient>();
        _googleClient.IsConfigured.Returns(true);
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>()).Returns(new SyncPreviewResult());
        _googleGroupSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>()).Returns(new SyncPreviewResult());
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new GroupSettingsDriftResult());
        _clock = new FakeClock(Instant.FromUtc(2026, 3, 9, 2, 0));

        _job = new GoogleResourceReconciliationJob(
            _googleSyncService,
            _googleGroupSync,
            _googleDriveSync,
            _googleClient,
            NullLogger<GoogleResourceReconciliationJob>.Instance,
            _clock);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    [HumansFact]
    public async Task ExecuteAsync_Run_SyncsDriveThenGroups()
    {
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new GroupSettingsDriftResult());

        await _job.ExecuteAsync();

        _googleSyncService.ReceivedCalls().Should().NotContain(call =>
            call.GetMethodInfo().ReturnType == typeof(Task<SyncPreviewResult>));
        await _googleGroupSync.Received(1)
            .ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>());
        await _googleDriveSync.Received(1)
            .ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ExecuteAsync_NoCredentials_SkipsEveryPhase()
    {
        _googleClient.IsConfigured.Returns(false);

        await _job.ExecuteAsync();

        _googleSyncService.ReceivedCalls().Should().BeEmpty();
        await _googleGroupSync.DidNotReceiveWithAnyArgs()
            .ReconcileAllAsync(default);
        await _googleDriveSync.DidNotReceiveWithAnyArgs()
            .ReconcileAllAsync(default);
        await _googleSyncService.DidNotReceiveWithAnyArgs()
            .CheckGroupSettingsAsync();
    }

    [HumansFact]
    public async Task ExecuteAsync_DriveErrors_FailsRunAfterAllPhases()
    {
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(new SyncPreviewResult
            {
                Diffs = [new ResourceSyncDiff { ErrorMessage = "Drive API failed" }]
            });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync());

        error.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("Drive access source reconcile");
        await _googleGroupSync.Received(1).ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task Shutdown_DistinguishesRequestedCancellationFromPhaseTimeout(bool requested)
    {
        using var shutdown = new CancellationTokenSource();
        var failure = new OperationCanceledException(shutdown.Token);
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new GroupSettingsDriftResult());
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, shutdown.Token)
            .Returns(async Task<SyncPreviewResult> (_) =>
            {
                if (requested) await shutdown.CancelAsync();
                throw failure;
            });
        var logger = new CapturingLogger<GoogleResourceReconciliationJob>();
        var job = new GoogleResourceReconciliationJob(_googleSyncService, _googleGroupSync, _googleDriveSync,
            _googleClient, logger, _clock);

        var error = await Xunit.Record.ExceptionAsync(() => job.ExecuteAsync(shutdown.Token));

        if (requested)
        {
            error.Should().BeSameAs(failure);
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Exception == null);
            logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        }
        else
        {
            error.Should().BeOfType<InvalidOperationException>();
            logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Exception == failure);
        }
        await _googleGroupSync.Received(requested ? 0 : 1).ReconcileAllAsync(SyncAction.Execute, shutdown.Token);
    }

    [HumansFact]
    public async Task Shutdown_ChecksBeforeStartingTheNextPhase()
    {
        using var shutdown = new CancellationTokenSource();
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, shutdown.Token)
            .Returns(async _ => { await shutdown.CancelAsync(); return new SyncPreviewResult(); });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync(shutdown.Token));

        error.Should().BeOfType<OperationCanceledException>();
        await _googleGroupSync.DidNotReceiveWithAnyArgs().ReconcileAllAsync(default);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ExecuteAsync_KnownGroupRejections_FailOnlyOnNewFailures(bool newFailure)
    {
        var diffs = new List<ResourceSyncDiff>
        {
            new() { ErrorMessage = "Previously rejected member", OnlyKnownRejections = true }
        };
        if (newFailure) diffs.Add(new ResourceSyncDiff { ErrorMessage = "New failure" });
        _googleGroupSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(new SyncPreviewResult { Diffs = diffs });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync());

        (error is InvalidOperationException).Should().Be(newFailure);
    }

    [HumansFact]
    public async Task ExecuteAsync_GroupErrors_FailRun()
    {
        _googleGroupSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(new SyncPreviewResult { Diffs = [new ResourceSyncDiff { ErrorMessage = "Group refused" }] });
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new GroupSettingsDriftResult());

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync());

        error!.Message.Should().Contain("Group membership reconcile");
    }

    [HumansFact]
    public async Task ExecuteAsync_SettingsCheckErrors_FailRun()
    {
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new GroupSettingsDriftResult
        {
            Reports = [new() { ErrorMessage = "Check failed" }]
        });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync());

        error!.Message.Should().Contain("Group settings check");
    }

    [HumansFact]
    public async Task Shutdown_Repairs_StopsNextGroup()
    {
        using var shutdown = new CancellationTokenSource();
        _googleSyncService.CheckGroupSettingsAsync(shutdown.Token).Returns(new GroupSettingsDriftResult
        {
            Reports = [Drift("fixed@example.org"), Drift("next@example.org")]
        });
        _googleSyncService.RemediateGroupSettingsAsync("fixed@example.org", shutdown.Token)
            .Returns(async _ => { await shutdown.CancelAsync(); return GroupSettingsRemediationResult.Success(); });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync(shutdown.Token));

        error.Should().BeOfType<OperationCanceledException>();
        await _googleSyncService.DidNotReceive().RemediateGroupSettingsAsync("next@example.org", Arg.Any<CancellationToken>());
    }

    private static GroupSettingsDriftReport Drift(string email) => new()
    {
        GroupEmail = email,
        Drifts = [new GroupSettingDrift("setting", "expected", "actual")]
    };
}
