using Humans.Google.Services;
using Humans.Google.Contracts;
using Humans.Google.Jobs;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Humans.Base.Constants;
using Humans.Notifications.Contracts;

namespace Humans.Google.Tests;

public class GoogleResourceReconciliationJobTests : IDisposable
{
    private readonly IGoogleSyncManagement _googleSyncService;
    private readonly IGoogleGroupSync _googleGroupSync;
    private readonly IGoogleDriveSync _googleDriveSync;
    private readonly IGoogleDriveActivityClient _googleClient;
    private readonly FakeClock _clock;
    private readonly INotificationService _notifications;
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
        _notifications = Substitute.For<INotificationService>();

        _job = new GoogleResourceReconciliationJob(
            _googleSyncService,
            _googleGroupSync,
            _googleDriveSync,
            _googleClient,
            _notifications,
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
    public async Task ExecuteAsync_WhenDriftCorrected_LinksAdminsToTheSyncPage()
    {
        _googleSyncService.EnforceInheritedAccessRestrictionsAsync(Arg.Any<CancellationToken>())
            .Returns(1);
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new GroupSettingsDriftResult());

        await _job.ExecuteAsync();

        await _notifications.Received(1).SendToRoleAsync(
            GoogleNotificationSources.GoogleDriftDetected,
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(),
            RoleNames.Admin,
            Arg.Any<string?>(),
            "/Google/Sync",
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ExecuteAsync_DriveErrors_NotifiesAdmins()
    {
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new GroupSettingsDriftResult());
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(new SyncPreviewResult
            {
                Diffs = [new ResourceSyncDiff { ErrorMessage = "Drive API failed" }]
            });

        await _job.ExecuteAsync();

        await _notifications.Received(1).SendToRoleAsync(
            GoogleNotificationSources.SyncError,
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(),
            RoleNames.Admin,
            Arg.Is<string?>(b => b != null && b.Contains("Drive access source reconcile")),
            "/Google/Sync",
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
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
            _googleClient, _notifications, logger, _clock);

        var error = await Xunit.Record.ExceptionAsync(() => job.ExecuteAsync(shutdown.Token));

        if (requested)
        {
            error.Should().BeSameAs(failure);
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Exception == null);
            logger.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        }
        else
        {
            error.Should().BeNull();
            logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Exception == failure);
        }
        await _googleGroupSync.Received(requested ? 0 : 1).ReconcileAllAsync(SyncAction.Execute, shutdown.Token);
    }

    [HumansFact]
    public async Task Shutdown_ChecksBeforeStartingTheNextPhase()
    {
        using var shutdown = new CancellationTokenSource();
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, shutdown.Token)
            .Returns(async _ =>
            {
                await shutdown.CancelAsync();
                return new SyncPreviewResult();
            });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync(shutdown.Token));

        error.Should().BeOfType<OperationCanceledException>();
        await _googleGroupSync.DidNotReceiveWithAnyArgs().ReconcileAllAsync(default);
    }

    [HumansFact]
    public async Task Shutdown_ReportsEarlierPhaseFailureBeforePropagatingCancellation()
    {
        using var shutdown = new CancellationTokenSource();
        var failure = new OperationCanceledException(shutdown.Token);
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, shutdown.Token).ThrowsAsync(new IOException("Drive failed"));
        _googleGroupSync.ReconcileAllAsync(SyncAction.Execute, shutdown.Token)
            .Returns(async Task<SyncPreviewResult> (_) =>
            {
                await shutdown.CancelAsync();
                throw failure;
            });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync(shutdown.Token));

        error.Should().BeSameAs(failure);
        await _notifications.Received(1).SendToRoleAsync(GoogleNotificationSources.SyncError,
            Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(), Arg.Any<string>(), RoleNames.Admin,
            Arg.Is<string?>(b => b != null && b.Contains("Drive access source reconcile")),
            "/Google/Sync", Arg.Any<string?>(), CancellationToken.None);
    }

    [HumansFact]
    public async Task Shutdown_FinishesBothNotificationsAfterTheLastPhase()
    {
        using var shutdown = new CancellationTokenSource();
        _googleDriveSync.ReconcileAllAsync(SyncAction.Execute, shutdown.Token).ThrowsAsync(new IOException("Drive failed"));
        _googleSyncService.EnforceInheritedAccessRestrictionsAsync(shutdown.Token).Returns(1);
        _googleSyncService.CheckGroupSettingsAsync(shutdown.Token)
            .Returns(async _ =>
            {
                await shutdown.CancelAsync();
                return new GroupSettingsDriftResult();
            });
        _notifications.SendToRoleAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });

        await _job.ExecuteAsync(shutdown.Token);

        _notifications.ReceivedCalls().Should().HaveCount(2);
        _notifications.ReceivedCalls().Should().AllSatisfy(call => call.GetArguments().Last().Should().Be(CancellationToken.None));
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ExecuteAsync_KnownGroupRejections_AlertOnlyOnNewFailures(bool newFailure)
    {
        var diffs = new List<ResourceSyncDiff>
        {
            new() { ErrorMessage = "Previously rejected member", OnlyKnownRejections = true }
        };
        if (newFailure) diffs.Add(new ResourceSyncDiff { ErrorMessage = "New failure" });
        _googleGroupSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(new SyncPreviewResult { Diffs = diffs });

        await _job.ExecuteAsync();

        _notifications.ReceivedCalls().Count(call =>
            Equals(call.GetArguments()[0], GoogleNotificationSources.SyncError)).Should().Be(newFailure ? 1 : 0);
    }

    [HumansFact]
    public async Task ExecuteAsync_GroupErrors_ReachFailureSummary()
    {
        _googleGroupSync.ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(new SyncPreviewResult { Diffs = [new ResourceSyncDiff { ErrorMessage = "Group refused" }] });
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new GroupSettingsDriftResult());

        await _job.ExecuteAsync();

        _notifications.ReceivedCalls().Should().ContainSingle(call =>
            Equals(call.GetArguments()[0], GoogleNotificationSources.SyncError)
            && ((string)call.GetArguments()[5]!).Contains("Group membership reconcile"));
    }

    [HumansFact]
    public async Task ExecuteAsync_SettingsCheckErrors_ReachFailureSummary()
    {
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new GroupSettingsDriftResult
        {
            Reports = [new() { ErrorMessage = "Check failed" }]
        });

        await _job.ExecuteAsync();

        _notifications.ReceivedCalls().Should().ContainSingle(call =>
            Equals(call.GetArguments()[0], GoogleNotificationSources.SyncError)
            && ((string)call.GetArguments()[5]!).Contains("Group settings check"));
    }

    [HumansFact]
    public async Task ExecuteAsync_SettingsSummary_CountsRepairs()
    {
        _googleSyncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new GroupSettingsDriftResult
        {
            Reports = [Drift("fixed@example.org"), Drift("failed@example.org")]
        });
        _googleSyncService.RemediateGroupSettingsAsync("fixed@example.org", Arg.Any<CancellationToken>())
            .Returns(GroupSettingsRemediationResult.Success());
        _googleSyncService.RemediateGroupSettingsAsync("failed@example.org", Arg.Any<CancellationToken>())
            .Returns(GroupSettingsRemediationResult.Failure("Repair refused"));

        await _job.ExecuteAsync();

        var drift = _notifications.ReceivedCalls().Single(call => Equals(call.GetArguments()[0], GoogleNotificationSources.GoogleDriftDetected));
        ((string)drift.GetArguments()[3]!).Should().Be("Google reconciliation fixed 1 drift issue(s)");
        var failure = _notifications.ReceivedCalls().Single(call => Equals(call.GetArguments()[0], GoogleNotificationSources.SyncError));
        ((string)failure.GetArguments()[5]!).Should().Contain("Group settings check");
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
            .Returns(async _ =>
            {
                await shutdown.CancelAsync();
                return GroupSettingsRemediationResult.Success();
            });

        var error = await Xunit.Record.ExceptionAsync(() => _job.ExecuteAsync(shutdown.Token));

        error.Should().BeOfType<OperationCanceledException>();
        await _googleSyncService.DidNotReceive().RemediateGroupSettingsAsync("next@example.org", Arg.Any<CancellationToken>());
        var drift = _notifications.ReceivedCalls().Single(call => Equals(call.GetArguments()[0], GoogleNotificationSources.GoogleDriftDetected));
        ((string)drift.GetArguments()[3]!).Should().Be("Google reconciliation fixed 1 drift issue(s)");
        drift.GetArguments()[^1].Should().Be(CancellationToken.None);
    }

    private static GroupSettingsDriftReport Drift(string email) =>
        new()
        {
            GroupEmail = email,
            Drifts = [new GroupSettingDrift("setting", "expected", "actual")]
        };
}
