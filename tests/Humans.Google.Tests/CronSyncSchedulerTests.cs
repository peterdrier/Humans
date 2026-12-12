using Humans.Base.Interfaces;
using Humans.Google.Contracts;
using Humans.Google.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Google.Tests;

/// <summary>
/// The scoped sync schedulers are where a membership change turns into autonomous Google
/// work. Without credentials that work would run the reconcilers against in-memory stubs
/// and record successful sync-log rows, so nothing may reach Cron.
/// </summary>
public sealed class CronSyncSchedulerTests
{
    private readonly ICronRunNow _cron = Substitute.For<ICronRunNow>();
    private readonly IGoogleDriveActivityClient _googleClient = Substitute.For<IGoogleDriveActivityClient>();

    private CronGoogleGroupSyncScheduler GroupScheduler() => new(
        _cron, _googleClient, NullLogger<CronGoogleGroupSyncScheduler>.Instance);

    private CronGoogleDriveAccessSyncScheduler DriveScheduler() => new(
        _cron, _googleClient, NullLogger<CronGoogleDriveAccessSyncScheduler>.Instance);

    [HumansFact]
    public void GroupScheduler_WithoutCredentials_RunsNothing()
    {
        _googleClient.IsConfigured.Returns(false);

        var scheduler = GroupScheduler();

        scheduler.Enqueue("team-group@example.org");
        scheduler.Schedule("team-group@example.org", TimeSpan.FromMinutes(15), retryAttempt: 1);

        _cron.DidNotReceiveWithAnyArgs().Run<IGoogleGroupSyncManagement>(default!, default!);
        _cron.DidNotReceiveWithAnyArgs().RunAfter<IGoogleGroupSyncManagement>(default!, default, default!);
    }

    [HumansFact]
    public void GroupScheduler_WithCredentials_RunsGroupSync()
    {
        _googleClient.IsConfigured.Returns(true);

        GroupScheduler().Enqueue("team-group@example.org");

        _cron.Received(1).Run(
            CronGoogleGroupSyncScheduler.JobId, Arg.Any<Func<IGoogleGroupSyncManagement, CancellationToken, Task>>());
    }

    [HumansFact]
    public void GroupScheduler_Retry_RunsAfterDelay()
    {
        _googleClient.IsConfigured.Returns(true);

        GroupScheduler().Schedule("team-group@example.org", TimeSpan.FromMinutes(15), retryAttempt: 1);

        _cron.Received(1).RunAfter(
            CronGoogleGroupSyncScheduler.JobId, TimeSpan.FromMinutes(15),
            Arg.Any<Func<IGoogleGroupSyncManagement, CancellationToken, Task>>());
    }

    [HumansFact]
    public void DriveScheduler_WithoutCredentials_RunsNothing()
    {
        _googleClient.IsConfigured.Returns(false);

        DriveScheduler().Enqueue("folder-id");

        _cron.DidNotReceiveWithAnyArgs().Run<IGoogleDriveSync>(default!, default!);
    }

    [HumansFact]
    public void DriveScheduler_WithCredentials_RunsDriveSync()
    {
        _googleClient.IsConfigured.Returns(true);

        DriveScheduler().Enqueue("folder-id");

        _cron.Received(1).Run(
            CronGoogleDriveAccessSyncScheduler.JobId, Arg.Any<Func<IGoogleDriveSync, CancellationToken, Task>>());
    }
}
