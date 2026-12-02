using Humans.Google.Domain;
using Humans.Google.Contracts;
using Humans.Google.Data;
using Humans.Teams.Contracts;
using NodaTime.Testing;
using AwesomeAssertions;
using Humans.Users.Contracts;
using Humans.Google.Services;
using Humans.Base.Enums;
using Microsoft.Extensions.Logging;
using NodaTime;
using NSubstitute;
using Humans.Google.Services.Workspace;
using Humans.Google.Tests.Infrastructure;

namespace Humans.Google.Tests;

public sealed class GoogleDriveAccessSyncServiceTests
{
    private readonly IGoogleDrivePermissionsClient _drivePermissions = Substitute.For<IGoogleDrivePermissionsClient>();
    private readonly IUserService _userService = Substitute.For<IUserService>();
    private readonly InMemoryWorkspaceIdentityRepository _identityRows = new();
    private readonly IWorkspaceIdentityManagement _identities;
    private readonly IUserEmailService _userEmailService = Substitute.For<IUserEmailService>();
    private readonly ISyncSettingsService _syncSettingsService = Substitute.For<ISyncSettingsService>();
    private readonly IGoogleSyncLogService _googleSyncLog = Substitute.For<IGoogleSyncLogService>();
    private readonly IGoogleSyncLogViewer _googleSyncLogViewer = Substitute.For<IGoogleSyncLogViewer>();
    private readonly IGoogleRemovalNotificationService _removalNotifications = Substitute.For<IGoogleRemovalNotificationService>();
    private readonly IGoogleResourceRepository _resources = Substitute.For<IGoogleResourceRepository>();
    private readonly RecordingLogger<GoogleDriveAccessSyncService> _logger = new();
    private readonly HashSet<string> _rejectedFolders = new(StringComparer.Ordinal);
    private readonly Instant _now = Instant.FromUtc(2026, 9, 10, 12, 0);
    private readonly FakeClock _clock;

    public GoogleDriveAccessSyncServiceTests()
    {
        _clock = new FakeClock(_now);
        _resources.GetRejectedDriveIdsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => _rejectedFolders.ToHashSet(StringComparer.Ordinal));
        _resources.RejectDriveResourceAsync(Arg.Any<string>(), Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(call => { _rejectedFolders.Add(call.Arg<string>()); return Task.CompletedTask; });
        _resources.ClearDriveRejectionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(_rejectedFolders.Remove(call.Arg<string>())));

        _identities = WorkspaceIdentityFakes.ResolvingThrough(_userService, _identityRows);
        _googleSyncLogViewer.GetForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<GoogleSyncLogView>());
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>())
            .Returns(SyncMode.AddAndRemove);
        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                new Dictionary<Guid, UserInfo>()));
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ReconcileAll_MissingFolder_IsNotRetriedNightly(bool registered)
    {
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            GoogleId = "missing",
            ResourceType = GoogleResourceType.DriveFolder,
        };
        if (registered)
            _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFolder, Arg.Any<CancellationToken>())
                .Returns([resource]);
        _drivePermissions.ListPermissionsAsync("missing", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionListResult(null, new GoogleClientError(404, "File not found")));
        var service = CreateService(new StaticSource("missing"));

        var first = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);
        var second = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        first.ErrorCount.Should().Be(1);
        second.ErrorCount.Should().Be(0);
        await _googleSyncLog.Received(1).LogAsync(GoogleSyncLogAction.ResourceRejected,
            registered ? resource.Id : Guid.Empty, Arg.Is<string>(text => text.Contains("missing", StringComparison.Ordinal)),
            nameof(GoogleDriveAccessSyncService), string.Empty, string.Empty, GoogleSyncSource.ScheduledSync,
            false, Arg.Is<string?>(error => error != null && error.Contains("automatic sync paused", StringComparison.Ordinal)),
            ct: CancellationToken.None);
        await _drivePermissions.Received(1).ListPermissionsAsync("missing", Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task ReconcileOne_RepairedFolder_ResumesScheduledSync(bool syncEnabled)
    {
        _rejectedFolders.Add("folder-1");
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            GoogleId = "folder-1",
            ResourceType = GoogleResourceType.DriveFolder,
            ErrorMessage = "automatic sync paused",
        };
        _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFolder, Arg.Any<CancellationToken>())
            .Returns([resource]);
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>())
            .Returns(syncEnabled ? SyncMode.AddAndRemove : SyncMode.None);
        StubFolder("folder-1");
        var service = CreateService(new StaticSource("folder-1"));

        var retry = await service.ReconcileOneAsync("folder-1", SyncAction.Execute,
            Xunit.TestContext.Current.CancellationToken, GoogleSyncSource.ManualSync);
        var scheduled = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        retry.ErrorMessage.Should().BeNull();
        _rejectedFolders.Should().BeEmpty();
        scheduled.Diffs.Should().ContainSingle();
        await _resources.Received().MarkSyncedManyAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(resource.Id)), _now, CancellationToken.None);
    }

    [HumansTheory]
    [Xunit.InlineData(404, SyncAction.Preview)]
    [Xunit.InlineData(403, SyncAction.Execute)]
    [Xunit.InlineData(503, SyncAction.Execute)]
    public async Task ReconcileAll_OtherFailures_RemainRetryable(int status, SyncAction action)
    {
        _drivePermissions.ListPermissionsAsync("folder-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionListResult(null, new GoogleClientError(status, "Unavailable")));
        var service = CreateService(new StaticSource("folder-1"));

        var result = await service.ReconcileAllAsync(action, Xunit.TestContext.Current.CancellationToken);

        result.ErrorCount.Should().Be(1);
        _rejectedFolders.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ReconcileAll_ReplacementFolder_IsNotBlocked()
    {
        _rejectedFolders.Add("old-folder");
        StubFolder("new-folder");
        var service = CreateService(new StaticSource("new-folder"));

        var result = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        var diff = result.Diffs.Should().ContainSingle().Which;
        diff.GoogleId.Should().Be("new-folder");
        diff.ErrorMessage.Should().BeNull();
    }

    public enum DetachedMutation { Grant, ChangeRole, Remove }

    [HumansTheory]
    [Xunit.InlineData(DetachedMutation.Grant)]
    [Xunit.InlineData(DetachedMutation.ChangeRole)]
    [Xunit.InlineData(DetachedMutation.Remove)]
    public async Task Shutdown_DetachedMutationCancellationPersistsAResourceError(DetachedMutation mutation)
    {
        using var shutdown = new CancellationTokenSource();
        var userId = Guid.NewGuid();
        var access = mutation == DetachedMutation.Remove ? Array.Empty<(Guid, DrivePermissionLevel)>()
            : new[] { (userId, mutation == DetachedMutation.ChangeRole ? DrivePermissionLevel.Viewer : DrivePermissionLevel.Contributor) };
        var service = CreateService(new StaticSource("folder-1", access));
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.NewGuid(),
            GoogleId = "folder-1",
            Name = "Folder",
            ResourceType = GoogleResourceType.DriveFolder
        };
        _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFolder, Arg.Any<CancellationToken>()).Returns(new[] { resource });
        StubUsers((userId, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", mutation switch
        {
            DetachedMutation.ChangeRole => [new DrivePermission("perm", "user", "organizer", "alice@nobodies.team", false)],
            DetachedMutation.Remove => [new DrivePermission("perm", "user", "reader", "old@nobodies.team", false)],
            _ => []
        });
        var failure = new OperationCanceledException("Detached Drive call stopped");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", CancellationToken.None)
            .Returns(async Task<DrivePermissionMutationResult> (_) => { await shutdown.CancelAsync(); throw failure; });
        _drivePermissions.UpdatePermissionAsync("folder-1", "perm", "reader", CancellationToken.None)
            .Returns(async Task<GoogleClientError?> (_) => { await shutdown.CancelAsync(); throw failure; });
        _drivePermissions.DeletePermissionAsync("folder-1", "perm", CancellationToken.None)
            .Returns(async Task<DrivePermissionDeleteResult> (_) => { await shutdown.CancelAsync(); throw failure; });

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, shutdown.Token);

        diff.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        await _resources.Received(1).SetErrorMessageManyAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(resource.Id)), diff.ErrorMessage!, CancellationToken.None);
        await _resources.DidNotReceiveWithAnyArgs().MarkSyncedManyAsync(default!, default);
        _logger.Messages.Should().Contain(message => message.Contains("Error syncing Drive resource"));
    }

    [HumansFact]
    public async Task Shutdown_DetachedStatusCancellationRemainsAFault()
    {
        using var shutdown = new CancellationTokenSource();
        var service = CreateService(new StaticSource("folder-1"));
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.NewGuid(),
            GoogleId = "folder-1",
            Name = "Folder",
            ResourceType = GoogleResourceType.DriveFolder
        };
        _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFolder, Arg.Any<CancellationToken>()).Returns(new[] { resource });
        StubFolder("folder-1");
        var failure = new OperationCanceledException("Status write stopped");
        _resources.MarkSyncedManyAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<Instant>(), CancellationToken.None)
            .Returns(async _ => { await shutdown.CancelAsync(); throw failure; });

        var error = await Xunit.Record.ExceptionAsync(() => service.ReconcileOneAsync("folder-1", SyncAction.Execute, shutdown.Token));

        error.Should().BeOfType<InvalidOperationException>().Which.InnerException.Should().BeSameAs(failure);
    }

    [HumansTheory]
    [Xunit.InlineData(true)]
    [Xunit.InlineData(false)]
    public async Task Shutdown_PermissionReadDistinguishesRequestedCancellationFromTimeout(bool requested)
    {
        using var shutdown = new CancellationTokenSource();
        var service = CreateService(new StaticSource("folder-1"));
        var failure = new OperationCanceledException(shutdown.Token);
        _drivePermissions.ListPermissionsAsync("folder-1", shutdown.Token)
            .Returns(async Task<DrivePermissionListResult> (_) =>
            {
                if (requested) await shutdown.CancelAsync();
                throw failure;
            });

        if (requested)
            (await Xunit.Record.ExceptionAsync(() => service.ReconcileOneAsync("folder-1", SyncAction.Preview, shutdown.Token))).Should().BeSameAs(failure);
        else
            (await service.ReconcileOneAsync("folder-1", SyncAction.Preview, shutdown.Token)).ErrorMessage.Should().Be(failure.Message);
    }

    [HumansFact]
    public async Task Shutdown_PathLookupTimeoutRetainsTheSourceFallback()
    {
        using var token = new CancellationTokenSource();
        var service = CreateService(new StaticSource("folder-1"));
        StubFolder("folder-1");
        _drivePermissions.GetFileAsync("folder-1", token.Token)
            .Returns(Task.FromException<DriveFileMetadataResult>(new OperationCanceledException("Path lookup timed out")));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Preview, token.Token);

        diff.ErrorMessage.Should().BeNull();
        await _drivePermissions.Received(1).ListPermissionsAsync("folder-1", token.Token);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_MissingMember_IsGranted()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1");

        _drivePermissions.CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.MembersToAdd.Should().ContainSingle().Which.Should().Be("alice@nobodies.team");
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "writer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData("create")]
    [Xunit.InlineData("update")]
    [Xunit.InlineData("delete")]
    public async Task ReconcileOneAsync_MutationFinishesBookkeepingAfterCallerCancellation(string mutation)
    {
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        var userId = Guid.NewGuid();
        var access = string.Equals(mutation, "delete", StringComparison.Ordinal)
            ? Array.Empty<(Guid, DrivePermissionLevel)>()
            : [(userId, string.Equals(mutation, "update", StringComparison.Ordinal) ? DrivePermissionLevel.Viewer : DrivePermissionLevel.Contributor)];
        var service = CreateService(new StaticSource("folder-1", access));
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.NewGuid(),
            GoogleId = "folder-1",
            Name = "Team folder",
            ResourceType = GoogleResourceType.DriveFolder,
            DrivePermissionLevel = DrivePermissionLevel.Contributor
        };
        _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFolder, Arg.Any<CancellationToken>()).Returns([resource]);
        if (!string.Equals(mutation, "delete", StringComparison.Ordinal)) StubUsers((userId, "Alice", "alice@nobodies.team"));
        var permission = mutation switch
        {
            "update" => new DrivePermission("perm-1", "user", "organizer", "alice@nobodies.team", false),
            "delete" => new DrivePermission("perm-1", "user", "reader", "old@nobodies.team", false),
            _ => null
        };
        StubFolder("folder-1", permission is null ? [] : [permission]);

        if (string.Equals(mutation, "create", StringComparison.Ordinal))
            _drivePermissions.CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", Arg.Any<CancellationToken>())
                .Returns(_ => { cancellation.Cancel(); return new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null); });
        else if (string.Equals(mutation, "update", StringComparison.Ordinal))
            _drivePermissions.UpdatePermissionAsync("folder-1", "perm-1", "reader", Arg.Any<CancellationToken>())
                .Returns(_ => { cancellation.Cancel(); return (GoogleClientError?)null; });
        else
            _drivePermissions.DeletePermissionAsync("folder-1", "perm-1", Arg.Any<CancellationToken>())
                .Returns(_ => { cancellation.Cancel(); return new DrivePermissionDeleteResult(DrivePermissionDeleteOutcome.Deleted, null); });

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, ct);

        if (string.Equals(mutation, "create", StringComparison.Ordinal))
        {
            await _drivePermissions.Received(1).CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", CancellationToken.None);
            await _googleSyncLog.Received(1).LogAsync(GoogleSyncLogAction.AccessGranted, resource.Id, Arg.Any<string>(),
                nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "writer", GoogleSyncSource.ScheduledSync,
                success: true, errorMessage: null, userId: userId, ct: CancellationToken.None);
        }
        else if (string.Equals(mutation, "update", StringComparison.Ordinal))
        {
            await _drivePermissions.Received(1).UpdatePermissionAsync("folder-1", "perm-1", "reader", CancellationToken.None);
            await _googleSyncLog.Received(1).LogAsync(GoogleSyncLogAction.AccessRevoked, resource.Id, Arg.Any<string>(),
                nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "reader", GoogleSyncSource.ScheduledSync,
                success: true, errorMessage: null, userId: userId, ct: CancellationToken.None);
        }
        else
        {
            await _drivePermissions.Received(1).DeletePermissionAsync("folder-1", "perm-1", CancellationToken.None);
            await _googleSyncLog.Received(1).LogAsync(GoogleSyncLogAction.AccessRevoked, resource.Id, Arg.Any<string>(),
                nameof(GoogleDriveAccessSyncService), "old@nobodies.team", "MEMBER", GoogleSyncSource.ScheduledSync,
                success: true, errorMessage: null, userId: null, ct: CancellationToken.None);
            await _removalNotifications.Received(1).NotifyRemovalAsync("old@nobodies.team", GoogleResourceType.DriveFolder,
                "Team folder", Arg.Any<string?>(), SyncRemovalReason.Reconciliation, CancellationToken.None);
        }
        await _resources.Received(1).MarkSyncedManyAsync(Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(resource.Id)),
            Arg.Any<Instant>(), CancellationToken.None);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_CancelledCallerStopsBeforeNextPermissionMutation()
    {
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1",
            (alice, DrivePermissionLevel.Contributor), (bob, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"), (bob, "Bob", "bob@nobodies.team"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", Arg.Any<string>(), "writer", Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cancellation.Cancel();
                return new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null);
            });

        Func<Task> act = () => service.ReconcileOneAsync("folder-1", SyncAction.Execute, ct);
        await act.Should().ThrowAsync<OperationCanceledException>();

        await _drivePermissions.Received(1).CreatePermissionAsync("folder-1", Arg.Any<string>(), "writer", CancellationToken.None);
        await _googleSyncLog.Received(1).LogAsync(Arg.Any<GoogleSyncLogAction>(), Arg.Any<Guid>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<GoogleSyncSource>(), Arg.Any<bool>(),
            Arg.Any<string?>(), Arg.Any<Guid?>(), CancellationToken.None);
    }

    [HumansTheory]
    [Xunit.InlineData("a.l.i.c.e+burn@googlemail.com", "alice@gmail.com", true)]
    [Xunit.InlineData("a.l.i.c.e@example.org", "alice@example.org", false)]
    public async Task ReconcileOneAsync_GmailIdentityAliasesMatchWithoutConflatingOtherDomains(
        string selected, string vendorEmail, bool sameIdentity)
    {
        var userId = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (userId, DrivePermissionLevel.Contributor)));
        StubUsers((userId, "Alice", selected));
        StubFolder("folder-1", new DrivePermission("permission-1", "user", "writer", vendorEmail, false));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Preview, Xunit.TestContext.Current.CancellationToken);

        diff.MembersToAdd.Should().HaveCount(sameIdentity ? 0 : 1);
        diff.MembersToRemove.Should().HaveCount(sameIdentity ? 0 : 1);
        if (sameIdentity)
            diff.Members.Should().ContainSingle().Which.State.Should().Be(MemberSyncState.Correct);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ReconcileOneAsync_SharedCanonicalAddress_GrantsOnce(bool reverseClaims)
    {
        var viewer = Guid.NewGuid();
        var contributor = Guid.NewGuid();
        var claims = new[]
        {
            (viewer, DrivePermissionLevel.Viewer),
            (contributor, DrivePermissionLevel.Contributor)
        };
        var service = CreateService(new StaticSource("folder-1",
            reverseClaims ? claims.Reverse().ToArray() : claims));
        StubUsers((viewer, "Viewer", "m.e.m.b.e.r+viewer@gmail.com"),
            (contributor, "Contributor", "member+contributor@googlemail.com"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "member@gmail.com", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Email = "member@gmail.com",
            ExpectedRole = "writer",
            UserId = (Guid?)contributor
        });
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "member@gmail.com", "writer", Arg.Any<CancellationToken>());
        await _drivePermissions.DidNotReceive()
            .CreatePermissionAsync("folder-1", Arg.Any<string>(), "reader", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_SharedDriveRejection_SkipsMemberNextRun()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(
                DrivePermissionCreateOutcome.Failed,
                new GoogleClientError(403, "Cannot share a shared drive with non Google accounts.")));
        _identities.SetStatusFromSyncAsync(alice, "alice@example.org", GoogleEmailStatus.Rejected, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _identityRows.Rows[alice] = new WorkspaceIdentityRecord
                {
                    UserId = alice,
                    Email = "alice@example.org",
                    Status = GoogleEmailStatus.Rejected,
                };
                return true;
            });

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);
        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _identities.Received(1).SetStatusFromSyncAsync(
            alice, "alice@example.org", GoogleEmailStatus.Rejected, Arg.Any<CancellationToken>());
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty,
            Arg.Is<string>(m => m.Contains("al***@example.org") && !m.Contains("alice@example.org")),
            nameof(GoogleDriveAccessSyncService), "alice@example.org", "writer",
            GoogleSyncSource.ScheduledSync, success: false, errorMessage: Arg.Any<string?>(), userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_RejectedAddress_KeepsHeldAccess()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        _identityRows.Rows[alice] = new WorkspaceIdentityRecord
        {
            UserId = alice,
            Email = "alice@example.org",
            Status = GoogleEmailStatus.Rejected,
        };
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "writer", "alice@example.org", false));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().ContainSingle().Which.State.Should().Be(MemberSyncState.Correct);
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .DeletePermissionAsync(null!, null!, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_GenericFailure_RetriesUnrejected()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(
                DrivePermissionCreateOutcome.Failed,
                new GoogleClientError(403, "The caller does not have permission")));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);
        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _identities.DidNotReceiveWithAnyArgs()
            .SetStatusFromSyncAsync(default, default!, default);
        await _drivePermissions.Received(2)
            .CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>());
    }

    private static readonly GoogleClientError GoogleInternalError =
        new(400, "Bad Request. User message: \"Sorry, an internal error has occurred and your request was not completed.\"");

    [HumansFact]
    public async Task ReconcileOneAsync_RepeatedInternalError_RejectsOnSecond()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, GoogleInternalError));
        RecordSyncLogTrailFor(alice);

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);
        await _identities.DidNotReceiveWithAnyArgs().SetStatusFromSyncAsync(default, default!, default);

        _clock.Advance(Duration.FromDays(1));
        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);
        await _identities.Received(1).SetStatusFromSyncAsync(
            alice, "alice@example.org", GoogleEmailStatus.Rejected, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileAllAsync_SameNamedFoldersError_DoesNotReject()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(
            new StaticSource("folder-1", "Shared", (alice, DrivePermissionLevel.Contributor)),
            new StaticSource("folder-2", "Shared", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        StubFolder("folder-2");
        _drivePermissions.CreatePermissionAsync(Arg.Any<string>(), "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, GoogleInternalError));
        RecordSyncLogTrailFor(alice);

        await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _identities.DidNotReceiveWithAnyArgs().SetStatusFromSyncAsync(default, default!, default);
    }

    /// <summary>Plays logged rows back through the viewer, newest first, as the real sync log does.</summary>
    private void RecordSyncLogTrailFor(Guid userId)
    {
        var trail = new List<GoogleSyncLogView>();
        _googleSyncLog.When(log => log.LogAsync(
                Arg.Any<GoogleSyncLogAction>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string>(), Arg.Any<GoogleSyncSource>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>()))
            .Do(call => trail.Insert(0, new GoogleSyncLogView(
                call.ArgAt<GoogleSyncLogAction>(0), _clock.GetCurrentInstant(),
                $"{call.ArgAt<string>(3)}: {call.ArgAt<string>(2)}", null,
                call.ArgAt<string>(4), call.ArgAt<string>(5), call.ArgAt<GoogleSyncSource>(6), call.ArgAt<bool>(7),
                call.ArgAt<string?>(8), call.ArgAt<Guid?>(9))));
        _googleSyncLogViewer.GetForUserAsync(userId, Arg.Any<CancellationToken>()).Returns(_ => trail.ToList());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_RateLimitedPermissionList_IsRetried()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        _drivePermissions.ListPermissionsAsync("folder-1", Arg.Any<CancellationToken>())
            .Returns(
                new DrivePermissionListResult(null, new GoogleClientError(403, "User rate limit exceeded.")),
                new DrivePermissionListResult([], null));
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.ErrorMessage.Should().BeNull();
        _delays.Should().ContainSingle();
    }

    [HumansFact]
    public async Task ReconcileOneAsync_TransientCreateFailure_RetriesThenGrants()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(
                new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, GoogleInternalError),
                new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, new GoogleClientError(503, "Backend Error")),
                new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.ErrorMessage.Should().BeNull();
        _delays.Should().HaveCount(2);
        await _drivePermissions.Received(3)
            .CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "alice@example.org", "writer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_TransientCreateFailureThenAlreadyExists_LogsGrant()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(
                new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, new GoogleClientError(503, "Backend Error")),
                new DrivePermissionMutationResult(DrivePermissionCreateOutcome.AlreadyExists, null));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "alice@example.org", "writer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_PersistentTransientFailure_GivesUp()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, GoogleInternalError));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.Received(3)
            .CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>());
        await _identities.DidNotReceiveWithAnyArgs()
            .SetStatusFromSyncAsync(default, default!, default);
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "alice@example.org", "writer",
            GoogleSyncSource.ScheduledSync, success: false, errorMessage: Arg.Any<string?>(), userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(403, "Cannot share a shared drive with non Google accounts.")]
    [Xunit.InlineData(403, "The caller does not have permission")]
    [Xunit.InlineData(400, "Invalid sharing policy")]
    public async Task ReconcileOneAsync_PermanentCreateFailure_IsNotRetried(int statusCode, string message)
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(
                DrivePermissionCreateOutcome.Failed, new GoogleClientError(statusCode, message)));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        _delays.Should().BeEmpty();
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_TransientRoleChangeFailure_RetriesThenChanges()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "organizer", "alice@nobodies.team", HasInheritedComponent: false));
        _drivePermissions.UpdatePermissionAsync("folder-1", "perm-1", "writer", Arg.Any<CancellationToken>())
            .Returns(new GoogleClientError(500, "Internal Error"), (GoogleClientError?)null);

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        _delays.Should().ContainSingle();
        await _drivePermissions.Received(2).UpdatePermissionAsync("folder-1", "perm-1", "writer", Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Is<string>(s => s.Contains("from organizer to writer")),
            nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "writer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_RefusedPlusAddress_GrantsBaseAddress()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice+burn@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice+burn@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, GoogleInternalError));
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.ErrorMessage.Should().BeNull();
        await _identities.Received(1).SetDriveEmailFromSyncAsync(
            alice, "alice+burn@example.org", "alice@example.org", Arg.Any<CancellationToken>());
        await _identities.DidNotReceiveWithAnyArgs().SetStatusFromSyncAsync(default, default!, default);
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty,
            Arg.Is<string>(m => m.Contains("in place of alice+burn@example.org")),
            nameof(GoogleDriveAccessSyncService), "alice@example.org", "writer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(503, "Backend Error")]
    [Xunit.InlineData(403, "The caller does not have permission")]
    public async Task ReconcileOneAsync_PlusAddressOutage_SkipsBaseAddress(int statusCode, string message)
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice+burn@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice+burn@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(
                DrivePermissionCreateOutcome.Failed, new GoogleClientError(statusCode, message)));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.DidNotReceive()
            .CreatePermissionAsync("folder-1", "alice@example.org", Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _identities.DidNotReceiveWithAnyArgs().SetDriveEmailFromSyncAsync(default, default!, default!);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_RefusedPlusBaseHasAccess_LogsChange()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice+burn@example.org"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice+burn@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, GoogleInternalError));
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@example.org", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.AlreadyExists, null));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _identities.Received(1).SetDriveEmailFromSyncAsync(
            alice, "alice+burn@example.org", "alice@example.org", Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty,
            Arg.Is<string>(m => m.Contains("in place of alice+burn@example.org")),
            nameof(GoogleDriveAccessSyncService), "alice@example.org", "writer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_RecordedDriveAddress_MatchesTheBasePermission()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice+burn@example.org"));
        _identities.GetDriveEmailsAsync(Arg.Any<CancellationToken>()).Returns(
            new Dictionary<Guid, DriveEmailOverride> { [alice] = new("alice+burn@example.org", "alice@example.org") });
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "writer", "alice@example.org", HasInheritedComponent: false));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().ContainSingle().Which.State.Should().Be(MemberSyncState.Correct);
        await _drivePermissions.DidNotReceiveWithAnyArgs().CreatePermissionAsync(default!, default!, default!);
        await _drivePermissions.DidNotReceiveWithAnyArgs().DeletePermissionAsync(default!, default!);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_DepartedFallbackMember_RemovalIsAttributedToThem()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1"));
        _identities.GetDriveEmailsAsync(Arg.Any<CancellationToken>()).Returns(
            new Dictionary<Guid, DriveEmailOverride> { [alice] = new("alice+burn@example.org", "alice@example.org") });
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "writer", "alice@example.org", HasInheritedComponent: false));
        _drivePermissions.DeletePermissionAsync("folder-1", "perm-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionDeleteResult(DrivePermissionDeleteOutcome.Deleted, null));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "alice@example.org", "MEMBER",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData("alice", "al")]
    [Xunit.InlineData("a😀lice", "a")]
    [Xunit.InlineData("😀lice", "😀")]
    [Xunit.InlineData("a", "a")]
    public async Task ReconcileOneAsync_BothAddressesRefused_ReportsOriginal(string localPart, string retainedPrefix)
    {
        var alice = Guid.NewGuid();
        var email = $"{localPart}+burn@example.org";
        var baseEmail = $"{localPart}@example.org";
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", email));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", email, "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(
                DrivePermissionCreateOutcome.Failed, new GoogleClientError(400, "The recipient has no Google account")));
        _drivePermissions.CreatePermissionAsync("folder-1", baseEmail, "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(
                DrivePermissionCreateOutcome.Failed, new GoogleClientError(400, "The recipient has no Google account")));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        var encode = () => new System.Text.UTF8Encoding(false, true).GetBytes(diff.ErrorMessage!);
        encode.Should().NotThrow();
        diff.ErrorMessage.Should().Contain($"{retainedPrefix}***+burn@example.org");
        diff.ErrorMessage.Should().NotContain(email);
        await _identities.DidNotReceiveWithAnyArgs().SetDriveEmailFromSyncAsync(default, default!, default!);
        await _identities.Received(1).SetStatusFromSyncAsync(
            alice, email, GoogleEmailStatus.Rejected, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_ExtraMember_IsRemoved()
    {
        var service = CreateService(new StaticSource("folder-1"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "reader", "old@nobodies.team", HasInheritedComponent: false));

        _drivePermissions.DeletePermissionAsync("folder-1", "perm-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionDeleteResult(DrivePermissionDeleteOutcome.Deleted, null));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.MembersToRemove.Should().ContainSingle().Which.Should().Be("old@nobodies.team");
        await _drivePermissions.Received(1).DeletePermissionAsync("folder-1", "perm-1", Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "old@nobodies.team", "MEMBER",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: null,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task ReconcileOneAsync_ExtraMember_AttributesRevocationToVerifiedAliasOwner(
        bool mixedPermission, bool mutationFails)
    {
        var owner = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1"));
        var permission = mixedPermission
            ? MixedPermission("writer", "reader") with { EmailAddress = "olduser@gmail.com" }
            : new DrivePermission("perm-1", "user", "writer", "olduser@gmail.com", false);
        StubFolder("folder-1", permission);
        _userEmailService.MatchByEmailsAsync(
                Arg.Is<IReadOnlyCollection<string>>(emails => emails.Contains("olduser@gmail.com")),
                Arg.Any<CancellationToken>())
            .Returns(new List<UserEmailMatch>
            {
                new("olduser@gmail.com", Guid.NewGuid(), false, false, _now),
                new("old.user+burn@googlemail.com", owner, true, true, _now)
            });
        var error = mutationFails ? new GoogleClientError(403, "permission denied") : null;
        _drivePermissions.DeletePermissionAsync("folder-1", "perm-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionDeleteResult(
                mutationFails ? DrivePermissionDeleteOutcome.Failed : DrivePermissionDeleteOutcome.Deleted, error));
        _drivePermissions.UpdatePermissionAsync("folder-1", "perm-1", "reader", Arg.Any<CancellationToken>())
            .Returns(error);

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().ContainSingle().Which.UserId.Should().Be(owner);
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "olduser@gmail.com", mixedPermission ? "reader" : "MEMBER",
            GoogleSyncSource.ScheduledSync, success: !mutationFails,
            errorMessage: Arg.Any<string?>(), userId: owner, ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData("reader", DrivePermissionLevel.Contributor, "writer")]
    [Xunit.InlineData("writer", DrivePermissionLevel.Viewer, "reader")]
    public async Task ReconcileOneAsync_DirectLevelChange_UpdatesInPlace(
        string currentRole, DrivePermissionLevel expectedLevel, string expectedRole)
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, expectedLevel)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", currentRole, "alice@nobodies.team", HasInheritedComponent: false));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.Received(1)
            .UpdatePermissionAsync("folder-1", "perm-1", expectedRole, Arg.Any<CancellationToken>());
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .DeletePermissionAsync(default!, default!);
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .CreatePermissionAsync(default!, default!, default!);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_CorrectMember_NoOp()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "writer", "alice@nobodies.team", HasInheritedComponent: false));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.MembersToAdd.Should().BeEmpty();
        diff.MembersToRemove.Should().BeEmpty();
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .CreatePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .DeletePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileAllAsync_TwoSourcesSameFolder_HighestRoleWins()
    {
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var service = CreateService(
            new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)),
            new StaticSource("folder-1", "Finance 2026", (alice, DrivePermissionLevel.Contributor), (bob, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"), (bob, "Bob", "bob@nobodies.team"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var result = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        result.ErrorCount.Should().Be(0);
        result.Diffs.Should().ContainSingle().Which.ResourceName.Should().Be("Finance 2026",
            "the union keeps whichever source named the folder");
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", Arg.Any<CancellationToken>());
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "bob@nobodies.team", "reader", Arg.Any<CancellationToken>());
        await _drivePermissions.DidNotReceive()
            .CreatePermissionAsync("folder-1", "alice@nobodies.team", "reader", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileAllAsync_FolderIdsDifferInCase_StaySeparate()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(
            new StaticSource("AbC123", (alice, DrivePermissionLevel.Viewer)),
            new StaticSource("abc123", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("AbC123");
        StubFolder("abc123");
        _drivePermissions.CreatePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var result = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        result.Diffs.Should().HaveCount(2);
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("AbC123", "alice@nobodies.team", "reader", Arg.Any<CancellationToken>());
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("abc123", "alice@nobodies.team", "reader", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_HandRaisedRole_PreviewListsPendingDowngrade()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "organizer", "alice@nobodies.team", HasInheritedComponent: false));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Preview, Xunit.TestContext.Current.CancellationToken);

        var member = diff.Members.Should().ContainSingle().Subject;
        member.State.Should().Be(MemberSyncState.Downgrade);
        member.CurrentRole.Should().Be("organizer");
        member.ExpectedRole.Should().Be("writer");
        diff.IsInSync.Should().BeFalse();
        await _drivePermissions.DidNotReceiveWithAnyArgs().UpdatePermissionAsync(default!, default!, default!);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_HandRaisedRole_IsDemoted()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "organizer", "alice@nobodies.team", HasInheritedComponent: false));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.Received(1).UpdatePermissionAsync("folder-1", "perm-1", "writer", Arg.Any<CancellationToken>());
        await _drivePermissions.DidNotReceiveWithAnyArgs().DeletePermissionAsync(default!, default!);
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Is<string>(s => s.Contains("from organizer to writer")),
            nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "writer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_HandRaisedRole_AddOnlyLeavesIt()
    {
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>())
            .Returns(SyncMode.AddOnly);
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "organizer", "alice@nobodies.team", HasInheritedComponent: false));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.DidNotReceiveWithAnyArgs().UpdatePermissionAsync(default!, default!, default!);
    }

    [HumansFact]
    public async Task ReconcileAllAsync_SourceThrows_HoldsRemovals()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new ThrowingSource(), new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1",
            new DrivePermission("perm-1", "user", "writer", "alice@nobodies.team", HasInheritedComponent: false),
            new DrivePermission("perm-2", "user", "reader", "other@nobodies.team", HasInheritedComponent: false));

        var result = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        result.Diffs.Should().ContainSingle().Which.ErrorMessage.Should().Contain("skipped");
        await _drivePermissions.DidNotReceiveWithAnyArgs().UpdatePermissionAsync(default!, default!, default!);
        await _drivePermissions.DidNotReceiveWithAnyArgs().DeletePermissionAsync(default!, default!);
    }

    [HumansFact]
    public async Task ReconcileAllAsync_CaseDistinctFolderIds_AreReconciledSeparately()
    {
        var service = CreateService(new StaticSource("folder-A"), new StaticSource("folder-a"));
        StubFolder("folder-A");
        StubFolder("folder-a");

        var result = await service.ReconcileAllAsync(SyncAction.Preview, Xunit.TestContext.Current.CancellationToken);

        result.ErrorCount.Should().Be(0);
        result.Diffs.Select(d => d.GoogleId).Should().Equal("folder-A", "folder-a");
        await _drivePermissions.Received(1).ListPermissionsAsync("folder-A", Arg.Any<CancellationToken>());
        await _drivePermissions.Received(1).ListPermissionsAsync("folder-a", Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileAllAsync_SourceThrows_OtherSourcesStillSync()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new ThrowingSource(), new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1");
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@nobodies.team", "reader", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        var result = await service.ReconcileAllAsync(SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        result.Diffs.Should().ContainSingle();
        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "alice@nobodies.team", "reader", Arg.Any<CancellationToken>());
        _logger.Messages.Should().Contain(m => m.Contains("threw", StringComparison.Ordinal));
    }

    [HumansFact]
    public async Task ReconcileAllAsync_OnlySourceThrows_FlagsResources()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.NewGuid(),
            GoogleId = "folder-1",
            Name = "Folder",
            ResourceType = GoogleResourceType.DriveFolder
        };
        _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFolder, Arg.Any<CancellationToken>())
            .Returns([resource]);

        var result = await CreateService(new ThrowingSource()).ReconcileAllAsync(SyncAction.Execute, ct);

        result.Diffs.Should().ContainSingle().Which.ErrorMessage.Should().Contain("source failed");
        await _resources.Received(1).SetErrorMessageManyAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(resource.Id)), Arg.Any<string>(), ct);
        await _resources.DidNotReceiveWithAnyArgs().MarkSyncedManyAsync(default!, default);
    }

    [HumansFact]
    public async Task ReconcileAllAsync_SourceThrowsInAddOnly_RecordsFailure()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>())
            .Returns(SyncMode.AddOnly);
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.NewGuid(),
            GoogleId = "folder-1",
            Name = "Folder",
            ResourceType = GoogleResourceType.DriveFolder
        };
        _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFolder, Arg.Any<CancellationToken>())
            .Returns([resource]);
        var service = CreateService(new ThrowingSource(), new StaticSource("folder-1"));
        StubFolder("folder-1");

        var result = await service.ReconcileAllAsync(SyncAction.Execute, ct);

        result.Diffs.Should().ContainSingle().Which.ErrorMessage.Should().Contain("source failed");
        await _resources.Received(1).SetErrorMessageManyAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(resource.Id)), Arg.Any<string>(), CancellationToken.None);
        await _resources.DidNotReceiveWithAnyArgs().MarkSyncedManyAsync(default!, default);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_MergeTombstone_IsFilteredOut()
    {
        // The read resolves merges forward, so an ACL entry keyed to an archived id
        // answers with the living survivor and the MergedToUserId test never sees a tombstone.
        // The entry must still grant nobody: it names an id that is no longer a human, and
        // handing the survivor access off it would be a silent grant nothing asked for.
        var archived = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (archived, DrivePermissionLevel.Contributor)));
        StubUsers((survivor, "Survivor", "survivor@nobodies.team"));
        ResolveTo(archived, survivor);
        StubFolder("folder-1");

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().BeEmpty();
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .CreatePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(UserState.Suspended)]
    [Xunit.InlineData(UserState.Rejected)]
    public async Task ReconcileOneAsync_SuspendedOrRejectedUser_IsFilteredOut(UserState state)
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        _usersById[alice] = _usersById[alice] with { State = state };
        StubFolder("folder-1");

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().BeEmpty();
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .CreatePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_NoUsableGoogleEmail_IsFilteredOut()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsersWithNoEmail(alice);
        StubFolder("folder-1");

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().BeEmpty();
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .CreatePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_SyncModeNone_DoesNotMutate()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1");
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>())
            .Returns(SyncMode.None);

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.MembersToAdd.Should().ContainSingle();
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .CreatePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_AddOnlyMode_DoesNotRemoveExtras()
    {
        var service = CreateService(new StaticSource("folder-1"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "reader", "old@nobodies.team", HasInheritedComponent: false));
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>())
            .Returns(SyncMode.AddOnly);

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.MembersToRemove.Should().ContainSingle();
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .DeletePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_InheritedBelowExpectedLevel_GrantsADirectPermission()
    {
        // Workgroup folders sit under a root that hands every Colaborador an inherited Viewer;
        // a member who is one must still be raised to Contributor on the group's own folder.
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission(
            "perm-root", "user", "reader", "alice@nobodies.team", HasInheritedComponent: true));
        _drivePermissions.CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Created, null));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.Received(1)
            .CreatePermissionAsync("folder-1", "alice@nobodies.team", "writer", Arg.Any<CancellationToken>());
        // The inherited permission is untouchable at this level; only the grant happens.
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .DeletePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_InheritedAtExpectedLevel_IsLeftAlone()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", new DrivePermission(
            "perm-root", "user", "writer", "alice@nobodies.team", HasInheritedComponent: true));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .CreatePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _drivePermissions.DidNotReceiveWithAnyArgs()
            .DeletePermissionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_UnregisteredFolder_NamesSourceFolder()
    {
        var service = CreateService(new StaticSource("1AbCdEfGhIjKlMnOpQrStUvWxYz0123456", "Finance 2026"));
        StubFolder("1AbCdEfGhIjKlMnOpQrStUvWxYz0123456",
            new DrivePermission("perm-1", "user", "reader", "old@nobodies.team", HasInheritedComponent: false));
        _drivePermissions.DeletePermissionAsync("1AbCdEfGhIjKlMnOpQrStUvWxYz0123456", "perm-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionDeleteResult(DrivePermissionDeleteOutcome.Deleted, null));

        var diff = await service.ReconcileOneAsync("1AbCdEfGhIjKlMnOpQrStUvWxYz0123456", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.ResourceName.Should().Be("Finance 2026");
        await _removalNotifications.Received(1).NotifyRemovalAsync(
            "old@nobodies.team", GoogleResourceType.DriveFolder, "Finance 2026", Arg.Any<string?>(),
            SyncRemovalReason.Reconciliation, Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Is<string>(d => d.Contains("Finance 2026")),
            nameof(GoogleDriveAccessSyncService), "old@nobodies.team", "MEMBER",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: null,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_UnregisteredFolder_PrefersDrivePath()
    {
        var service = CreateService(new StaticSource("sub-folder", "Finance 2026"));
        StubFolder("sub-folder", new DrivePermission("perm-1", "user", "reader", "old@nobodies.team", HasInheritedComponent: false));
        _drivePermissions.DeletePermissionAsync("sub-folder", "perm-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionDeleteResult(DrivePermissionDeleteOutcome.Deleted, null));
        _drivePermissions.GetFileAsync("sub-folder", Arg.Any<CancellationToken>())
            .Returns(new DriveFileMetadataResult(new DriveFileMetadata("sub-folder", "Finance 2026", ["wg-root"], "drive-1", null), null));
        _drivePermissions.GetFileAsync("wg-root", Arg.Any<CancellationToken>())
            .Returns(new DriveFileMetadataResult(new DriveFileMetadata("wg-root", "Workgroups", ["drive-1"], "drive-1", null), null));
        _drivePermissions.GetFileAsync("drive-1", Arg.Any<CancellationToken>())
            .Returns(new DriveFileMetadataResult(new DriveFileMetadata("drive-1", null, null, "drive-1", null), null));
        _drivePermissions.GetSharedDriveAsync("drive-1", Arg.Any<CancellationToken>())
            .Returns(new SharedDriveMetadataResult(new SharedDriveMetadata("Nobodies"), null));

        var diff = await service.ReconcileOneAsync("sub-folder", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.ResourceName.Should().Be("Nobodies / Workgroups / Finance 2026");
        await _removalNotifications.Received(1).NotifyRemovalAsync(
            "old@nobodies.team", GoogleResourceType.DriveFolder, "Nobodies / Workgroups / Finance 2026", Arg.Any<string?>(),
            SyncRemovalReason.Reconciliation, Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Is<string>(d => d.Contains("Nobodies / Workgroups / Finance 2026")),
            nameof(GoogleDriveAccessSyncService), "old@nobodies.team", "MEMBER",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: null,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(true, "Nobodies")]
    [Xunit.InlineData(false, "Workgroups")]
    public async Task ReconcileOneAsync_UnregisteredDriveRoot_NamesDrive(bool driveNameKnown, string expectedName)
    {
        var service = CreateService(new StaticSource("drive-1", "Workgroups"));
        StubFolder("drive-1", new DrivePermission("perm-1", "user", "reader", "old@nobodies.team", HasInheritedComponent: false));
        _drivePermissions.DeletePermissionAsync("drive-1", "perm-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionDeleteResult(DrivePermissionDeleteOutcome.Deleted, null));
        // Drive reads a Shared Drive root as an anonymous folder called "Drive" with no parents.
        _drivePermissions.GetFileAsync("drive-1", Arg.Any<CancellationToken>())
            .Returns(new DriveFileMetadataResult(new DriveFileMetadata("drive-1", "Drive", null, "drive-1", null), null));
        _drivePermissions.GetSharedDriveAsync("drive-1", Arg.Any<CancellationToken>())
            .Returns(driveNameKnown
                ? new SharedDriveMetadataResult(new SharedDriveMetadata("Nobodies"), null)
                : new SharedDriveMetadataResult(null, new GoogleClientError(503, "unavailable")));

        var diff = await service.ReconcileOneAsync("drive-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.ResourceName.Should().Be(expectedName);
        await _removalNotifications.Received(1).NotifyRemovalAsync(
            "old@nobodies.team", GoogleResourceType.DriveFolder, expectedName, Arg.Any<string?>(),
            SyncRemovalReason.Reconciliation, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_FailedRemoval_DoesNotNotifyTheFormerMember()
    {
        var service = CreateService(new StaticSource("folder-1"));
        StubFolder("folder-1", new DrivePermission("perm-1", "user", "reader", "old@nobodies.team", HasInheritedComponent: false));
        _drivePermissions.DeletePermissionAsync("folder-1", "perm-1", Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionDeleteResult(
                DrivePermissionDeleteOutcome.Failed, new GoogleClientError(500, "boom")));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _removalNotifications.DidNotReceiveWithAnyArgs().NotifyRemovalAsync(
            Arg.Any<string>(), Arg.Any<GoogleResourceType>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<SyncRemovalReason>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReconcileOneAsync_MixedWriterBecomesViewer_ReportsPendingDowngrade()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", MixedPermission("writer", "reader"));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Preview, Xunit.TestContext.Current.CancellationToken);

        var member = diff.Members.Should().ContainSingle().Subject;
        member.State.Should().Be(MemberSyncState.Downgrade);
        member.ExpectedRole.Should().Be("reader");
    }

    [HumansFact]
    public async Task ReconcileOneAsync_MixedWriterLeaves_ReportsDirectElevationToRemove()
    {
        var service = CreateService(new StaticSource("folder-1"));
        StubFolder("folder-1", MixedPermission("writer", "reader"));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Preview, Xunit.TestContext.Current.CancellationToken);

        var member = diff.Members.Should().ContainSingle().Subject;
        member.State.Should().Be(MemberSyncState.Extra);
        member.ExpectedRole.Should().Be("reader", "inherited access remains after the direct elevation is removed");
    }

    [HumansTheory]
    [Xunit.InlineData(false, "reader")]
    [Xunit.InlineData(true, "reader")]
    [Xunit.InlineData(false, "commenter")]
    [Xunit.InlineData(true, "commenter")]
    public async Task ReconcileOneAsync_MixedElevationRemoved_KeepsInheritedFloor(
        bool departedOrRetired, string inheritedRole)
    {
        var alice = Guid.NewGuid();
        var service = CreateService(departedOrRetired
            ? new StaticSource("folder-1")
            : new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", MixedPermission("writer", "reader", inheritedRole));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty,
            Arg.Is<string>(text => text.Contains($"from writer to {inheritedRole}", StringComparison.Ordinal)),
            nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", inheritedRole,
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null,
            userId: departedOrRetired ? null : alice, ct: Arg.Any<CancellationToken>());

        // Drive may retain equal direct/inherited components or return only inheritance.
        // Neither representation should trigger another update or an impossible delete.
        foreach (var permission in new[]
        {
            MixedPermission(inheritedRole, inheritedRole),
            new DrivePermission("perm-1", "user", inheritedRole, "alice@nobodies.team", HasInheritedComponent: true),
        })
        {
            StubFolder("folder-1", permission);
            var settled = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);
            settled.IsInSync.Should().BeTrue();
        }

        await _drivePermissions.Received(1)
            .UpdatePermissionAsync("folder-1", "perm-1", inheritedRole, Arg.Any<CancellationToken>());
        await _drivePermissions.DidNotReceiveWithAnyArgs().DeletePermissionAsync(default!, default!);
        await _drivePermissions.DidNotReceiveWithAnyArgs().CreatePermissionAsync(default!, default!, default!);
        await _removalNotifications.DidNotReceiveWithAnyArgs().NotifyRemovalAsync(
            default!, default, default, default!, default);
    }

    [HumansTheory]
    [Xunit.InlineData(SyncAction.Preview, (int)SyncMode.AddAndRemove, false)]
    [Xunit.InlineData(SyncAction.Preview, (int)SyncMode.AddAndRemove, true)]
    [Xunit.InlineData(SyncAction.Execute, (int)SyncMode.None, false)]
    [Xunit.InlineData(SyncAction.Execute, (int)SyncMode.None, true)]
    [Xunit.InlineData(SyncAction.Execute, (int)SyncMode.AddOnly, false)]
    [Xunit.InlineData(SyncAction.Execute, (int)SyncMode.AddOnly, true)]
    public async Task ReconcileOneAsync_MixedDowngrade_RespectsSyncMode(
        SyncAction action, int modeValue, bool departed)
    {
        var mode = (SyncMode)modeValue;
        var alice = Guid.NewGuid();
        var service = CreateService(departed
            ? new StaticSource("folder-1")
            : new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", MixedPermission("writer", "reader"));
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>()).Returns(mode);

        var diff = await service.ReconcileOneAsync("folder-1", action, Xunit.TestContext.Current.CancellationToken);

        diff.IsInSync.Should().BeFalse("the mode stops writes without hiding drift");
        DriveWrites().Should().ContainSingle().Which
            .GetMethodInfo().Name.Should().Be(nameof(IGoogleDrivePermissionsClient.ListPermissionsAsync));
    }

    [HumansFact]
    public async Task ReconcileOneAsync_MixedElevationAddOnly_Updates()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.ContentManager)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", MixedPermission("writer", "reader"));
        _syncSettingsService.GetModeAsync(SyncServiceType.GoogleDrive, Arg.Any<CancellationToken>()).Returns(SyncMode.AddOnly);

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _drivePermissions.Received(1)
            .UpdatePermissionAsync("folder-1", "perm-1", "fileOrganizer", Arg.Any<CancellationToken>());
        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessGranted, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "fileOrganizer",
            GoogleSyncSource.ScheduledSync, success: true, errorMessage: null, userId: alice,
            ct: Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task ReconcileOneAsync_MixedUpdateFails_LogsFailureWithoutRemovalNotice(bool departed)
    {
        var alice = Guid.NewGuid();
        var service = CreateService(departed
            ? new StaticSource("folder-1")
            : new StaticSource("folder-1", (alice, DrivePermissionLevel.Viewer)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", MixedPermission("writer", "reader"));
        _drivePermissions.UpdatePermissionAsync("folder-1", "perm-1", "reader", Arg.Any<CancellationToken>())
            .Returns(new GoogleClientError(403, "forbidden"));

        await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        await _googleSyncLog.Received(1).LogAsync(
            GoogleSyncLogAction.AccessRevoked, Guid.Empty, Arg.Any<string>(),
            nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "reader",
            GoogleSyncSource.ScheduledSync, success: false,
            errorMessage: Arg.Is<string>(text => text.Contains("403", StringComparison.Ordinal)),
            userId: departed ? null : alice, ct: Arg.Any<CancellationToken>());
        _googleSyncLog.ReceivedCalls().Should().ContainSingle();
        await _drivePermissions.DidNotReceiveWithAnyArgs().DeletePermissionAsync(default!, default!);
        await _drivePermissions.DidNotReceiveWithAnyArgs().CreatePermissionAsync(default!, default!, default!);
        await _removalNotifications.DidNotReceiveWithAnyArgs().NotifyRemovalAsync(
            default!, default, default, default!, default);
    }

    [HumansFact]
    public async Task ReconcileOneAsync_MixedWriterStillExpected_NoMutation()
    {
        var alice = Guid.NewGuid();
        var service = CreateService(new StaticSource("folder-1", (alice, DrivePermissionLevel.Contributor)));
        StubUsers((alice, "Alice", "alice@nobodies.team"));
        StubFolder("folder-1", MixedPermission("writer", "reader"));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.Members.Should().ContainSingle().Which.State.Should().Be(MemberSyncState.Correct);
        DriveWrites().Should().ContainSingle().Which
            .GetMethodInfo().Name.Should().Be(nameof(IGoogleDrivePermissionsClient.ListPermissionsAsync));
    }

    [HumansFact]
    public async Task ReconcileOneAsync_InheritedOwnerExtras_AreUntouched()
    {
        var service = CreateService(new StaticSource("folder-1"));
        StubFolder("folder-1",
            new DrivePermission("inherited", "user", "writer", "inherited@nobodies.team", true),
            new DrivePermission("owner", "user", "owner", "owner@nobodies.team", false),
            new DrivePermission("service", "user", "writer", "bot@project.iam.gserviceaccount.com", false));

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.IsInSync.Should().BeTrue();
        DriveWrites().Should().ContainSingle().Which
            .GetMethodInfo().Name.Should().Be(nameof(IGoogleDrivePermissionsClient.ListPermissionsAsync));
    }

    // Use the actual connector mapping so dropping either permissionDetails component
    // reproduces the production failure, rather than testing an impossible DTO shape.
    private static DrivePermission MixedPermission(string directRole, params string[] inheritedRoles)
    {
        var permission = new global::Google.Apis.Drive.v3.Data.Permission
        {
            Id = "perm-1",
            Type = "user",
            Role = directRole,
            EmailAddress = "alice@nobodies.team",
            PermissionDetails =
            [
                .. inheritedRoles.Select(role => new global::Google.Apis.Drive.v3.Data.Permission.PermissionDetailsData
                    { Inherited = true, Role = role, PermissionType = "member" }),
                new() { Inherited = false, Role = directRole, PermissionType = "file" }
            ]
        };
        return (DrivePermission)typeof(GoogleDrivePermissionsClient)
            .GetMethod("MapPermission", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [permission])!;
    }

    [HumansFact]
    public async Task ReconcileOneAsync_UnclaimedFolder_ReturnsError()
    {
        var service = CreateService();

        var diff = await service.ReconcileOneAsync("folder-1", SyncAction.Execute, Xunit.TestContext.Current.CancellationToken);

        diff.ErrorMessage.Should().Be("No Google Drive access source claims this folder");
    }

    [HumansTheory]
    [Xunit.InlineData("The recipient has no Google account", true)]
    [Xunit.InlineData("Invalid sharing policy", false)]
    public async Task LinkedFile_FailedGrant_KeepsMetadataError(string message, bool rejected)
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var userId = Guid.NewGuid();
        var resource = new TeamGoogleResource
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.NewGuid(),
            GoogleId = "file-1",
            Name = "Team document",
            ResourceType = GoogleResourceType.DriveFile,
            Url = "https://drive.google.com/file/d/file-1",
            DrivePermissionLevel = DrivePermissionLevel.Contributor
        };
        _resources.GetActiveByResourceTypeAsync(GoogleResourceType.DriveFile, Arg.Any<CancellationToken>())
            .Returns([resource]);
        var link = new TeamLink("Team", "team", "Contributor");
        var source = Substitute.For<IGoogleDriveAccessSource>();
        source.GetExpectedAccessAsync("file-1", Arg.Any<CancellationToken>()).Returns(
            new Dictionary<string, GoogleDriveAccessClaim>(StringComparer.Ordinal)
            {
                ["file-1"] = new(new() { [userId] = DrivePermissionLevel.Contributor }, [link],
                    new Dictionary<Guid, IReadOnlyList<TeamLink>> { [userId] = [link] })
            });
        StubUsers((userId, "Alice", "alice@nobodies.team"));
        StubFolder("file-1");
        _drivePermissions.CreatePermissionAsync("file-1", "alice@nobodies.team", "writer", CancellationToken.None)
            .Returns(new DrivePermissionMutationResult(DrivePermissionCreateOutcome.Failed, new GoogleClientError(400, message)));

        var diff = await CreateService(source).ReconcileOneAsync("file-1", SyncAction.Execute, ct, GoogleSyncSource.ManualSync);

        diff.ResourceId.Should().Be(resource.Id);
        diff.ResourceType.Should().Be("DriveFile");
        diff.ResourceName.Should().Be(resource.Name);
        diff.Url.Should().Be(resource.Url);
        diff.LinkedTeams.Should().Equal(link);
        diff.Members.Single().TeamLinks.Should().Equal(link);
        diff.ErrorMessage.Should().Contain(message);
        await _resources.Received(1).SetErrorMessageManyAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(resource.Id)), Arg.Is<string>(error => error.Contains(message)), CancellationToken.None);
        await _resources.DidNotReceiveWithAnyArgs().MarkSyncedManyAsync(default!, default);
        if (rejected)
            await _identities.Received(1).SetStatusFromSyncAsync(
                userId, "alice@nobodies.team", GoogleEmailStatus.Rejected, CancellationToken.None);
        else
            await _identities.DidNotReceiveWithAnyArgs().SetStatusFromSyncAsync(default, default!, default);
        await _googleSyncLog.Received(1).LogAsync(GoogleSyncLogAction.AccessGranted, resource.Id,
            Arg.Any<string>(), nameof(GoogleDriveAccessSyncService), "alice@nobodies.team", "writer",
            GoogleSyncSource.ManualSync, success: false, errorMessage: Arg.Any<string?>(), userId: userId, ct: CancellationToken.None);
    }

    private GoogleDriveAccessSyncService CreateService(params IGoogleDriveAccessSource[] sources) => new(
        sources,
        _drivePermissions,
        _userService,
        _identities,
        _userEmailService,
        _syncSettingsService,
        _googleSyncLog,
        _googleSyncLogViewer,
        _removalNotifications,
        _resources,
        Substitute.For<ITeamService>(),
        Substitute.For<ITeamResourceManagement>(),
        _clock,
        _logger)
    {
        Delay = (backoff, _) =>
        {
            _delays.Add(backoff);
            return Task.CompletedTask;
        }
    };

    private readonly List<TimeSpan> _delays = [];

    private readonly Dictionary<Guid, UserInfo> _usersById = new();

    /// <summary>Every Drive call except the path walk, which reads metadata for display and never mutates.</summary>
    private IEnumerable<NSubstitute.Core.ICall> DriveWrites() => _drivePermissions.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name is not (nameof(IGoogleDrivePermissionsClient.GetFileAsync)
            or nameof(IGoogleDrivePermissionsClient.GetSharedDriveAsync)));

    private void StubUsers(params (Guid UserId, string DisplayName, string Email)[] users)
    {
        foreach (var u in users)
        {
            var user = new User { Id = u.UserId, DisplayName = u.DisplayName, CreatedAt = _now };
            _usersById[u.UserId] = UserInfoFixtures.FromUser(user);
        }

        WireUserLookups(users.Select(u => (u.UserId, u.Email)).ToArray());
    }

    private void StubUsersWithNoEmail(Guid userId)
    {
        var user = new User { Id = userId, DisplayName = "NoEmail", CreatedAt = _now };
        _usersById[userId] = UserInfoFixtures.FromUser(user);

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var requested = call.ArgAt<IEnumerable<Guid>>(0).ToHashSet();
                IReadOnlyDictionary<Guid, UserInfo> dict = _usersById
                    .Where(kv => requested.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                return new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(dict);
            });

    }

    /// <summary>Answers <paramref name="requestedId"/> with the survivor's record and the
    /// survivor's addresses, the way Users resolves a merge tombstone forward.</summary>
    private void ResolveTo(Guid requestedId, Guid survivorId)
    {
        _usersById[requestedId] = _usersById[survivorId];
    }

    private void WireUserLookups((Guid UserId, string Email)[] emails)
    {
        foreach (var (id, email) in emails)
            if (_usersById.TryGetValue(id, out var user))
                _usersById[id] = user with
                {
                    UserEmails = [new UserEmailInfo(Guid.NewGuid(), email, true, false,
                        null, null, null, null, _now, _now)]
                };

        _userService.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var requested = call.ArgAt<IEnumerable<Guid>>(0).ToHashSet();
                IReadOnlyDictionary<Guid, UserInfo> dict = _usersById
                    .Where(kv => requested.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                return new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(dict);
            });

    }

    private void StubFolder(string folderId, params DrivePermission[] currentPermissions)
    {
        _drivePermissions.ListPermissionsAsync(folderId, Arg.Any<CancellationToken>())
            .Returns(new DrivePermissionListResult(currentPermissions, null));
    }

    private sealed class StaticSource(string folderId, params (Guid UserId, DrivePermissionLevel Level)[] access)
        : IGoogleDriveAccessSource
    {
        private readonly string? _resourceName;

        public StaticSource(string folderId, string resourceName, params (Guid UserId, DrivePermissionLevel Level)[] access)
            : this(folderId, access) => _resourceName = resourceName;

        public Task<Dictionary<string, GoogleDriveAccessClaim>> GetExpectedAccessAsync(
            string? folderId2 = null,
            CancellationToken ct = default)
        {
            if (folderId2 is not null && !string.Equals(folderId2, folderId, StringComparison.Ordinal))
                return Task.FromResult(new Dictionary<string, GoogleDriveAccessClaim>(StringComparer.Ordinal));

            return Task.FromResult(new Dictionary<string, GoogleDriveAccessClaim>(StringComparer.Ordinal)
            {
                [folderId] = new(access.ToDictionary(a => a.UserId, a => a.Level), ResourceName: _resourceName)
            });
        }
    }

    private sealed class ThrowingSource : IGoogleDriveAccessSource
    {
        public Task<Dictionary<string, GoogleDriveAccessClaim>> GetExpectedAccessAsync(
            string? folderId = null,
            CancellationToken ct = default)
            => throw new InvalidOperationException("boom");
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
