using Humans.Google.Domain;
using Humans.Base.Enums;
using Humans.Google.Contracts;
using AwesomeAssertions;
using Humans.Users.Contracts;
using Humans.Google.Controllers;
using Humans.Google.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Humans.Google.Services;
using Humans.Teams.Contracts;

namespace Humans.Google.Tests;

/// <summary>
/// An admin closing the tab must not tear a Workspace reconcile in half: the execute paths hand
/// the sync service a token that is not the request's.
/// </summary>
public class GoogleControllerSyncCancellationTests
{
    private readonly ILogger<GoogleController> _logger = Substitute.For<ILogger<GoogleController>>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly ITeamResourceManagement _resources = Substitute.For<ITeamResourceManagement>();
    private readonly IGoogleAdminService _admin = Substitute.For<IGoogleAdminService>();
    private readonly IGoogleSyncManagement _syncService = Substitute.For<IGoogleSyncManagement>();
    private readonly IGoogleDriveSync _driveSync = Substitute.For<IGoogleDriveSync>();
    private readonly IGoogleGroupSync _groupSync = Substitute.For<IGoogleGroupSync>();
    private readonly IEmailProvisioningService _provisioning = Substitute.For<IEmailProvisioningService>();

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task DiagnosticChecks_Cancellation_SeparatesCallerDependency(bool groupSettings, bool callerAborted)
    {
        var controller = BuildSut(alreadyAbortedRequest: callerAborted);
        var failure = new OperationCanceledException(controller.HttpContext.RequestAborted);
        _admin.DetectEmailRenamesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<EmailRenameDetectionResult>(failure));
        _syncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<GroupSettingsDriftResult>(failure));
        Func<Task<IActionResult>> act = groupSettings ? controller.CheckGroupSettings : controller.CheckEmailRenames;
        if (callerAborted)
            (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(failure);
        else
            (await act()).Should().BeOfType<RedirectToActionResult>().Which.ActionName.Should().Be(nameof(GoogleController.Index));

        var resultKey = groupSettings ? Base.Constants.TempDataKeys.GroupSettingsResult : Base.Constants.TempDataKeys.EmailRenameResult;
        controller.TempData.ContainsKey(resultKey).Should().BeFalse();
        var args = _logger.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        args[0].Should().Be(callerAborted ? LogLevel.Warning : LogLevel.Error);
        args[3].Should().BeSameAs(callerAborted ? null : failure);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task AllGroups_Cancellation_SeparatesCallerDependency(bool callerAborted)
    {
        var controller = BuildSut(alreadyAbortedRequest: callerAborted);
        var failure = new OperationCanceledException("Group listing cancelled", controller.HttpContext.RequestAborted);
        _syncService.GetAllDomainGroupsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<AllGroupsResult>(failure));
        var act = () => controller.AllGroups();
        if (callerAborted) (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(failure);
        else (await act()).Should().BeOfType<RedirectToActionResult>().Which.ActionName.Should().Be(nameof(GoogleController.Index));

        var args = _logger.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        args[0].Should().Be(callerAborted ? LogLevel.Warning : LogLevel.Error);
        args[3].Should().BeSameAs(callerAborted ? null : failure);
    }

    [HumansFact]
    public async Task Accounts_UnorderedAccounts_SortsEmails()
    {
        var controller = BuildSut(alreadyAbortedRequest: false);
        var second = new WorkspaceAccountInfo("Zara@nobodies.team", "Zara", "", false,
            DateTime.UnixEpoch, null, null, null, false, false);
        var first = second with { PrimaryEmail = "aaron@nobodies.team" };
        _admin.GetWorkspaceAccountListAsync(Arg.Any<CancellationToken>())
            .Returns(new WorkspaceAccountListResult([second, first]));
        var view = (await controller.Accounts()).Should().BeOfType<ViewResult>().Subject;
        var model = view.Model.Should().BeOfType<WorkspaceAccountListResult>().Subject;
        model.Accounts.Select(a => a.PrimaryEmail).Should().Equal(first.PrimaryEmail, second.PrimaryEmail);
        model.TotalAccounts.Should().Be(2);
        model.MissingTwoFactorCount.Should().Be(2);
    }

    [HumansFact]
    public async Task SyncExecute_Aborted_IgnoresRequestToken()
    {
        var received = CaptureSingleResourceToken();
        var controller = BuildSut(alreadyAbortedRequest: true);

        await controller.SyncExecute(Guid.NewGuid());

        received.Value.IsCancellationRequested.Should().BeFalse(
            "an aborted browser request must not abort a write-performing reconcile");
    }

    [HumansFact]
    public async Task SyncExecuteAll_Drive_IgnoresAbortedToken()
    {
        var received = CaptureByTypeToken();
        var controller = BuildSut(alreadyAbortedRequest: true);

        await controller.SyncExecuteAll(GoogleResourceType.DriveFolder);

        await _driveSync.Received(1).ReconcileAllAsync(SyncAction.Execute, CancellationToken.None,
            GoogleResourceType.DriveFolder, GoogleSyncSource.ManualSync);
        received.Value.IsCancellationRequested.Should().BeFalse();
    }

    [HumansFact]
    public async Task SyncExecuteAll_Groups_IgnoresAbortedToken()
    {
        var received = new Box();
        _groupSync
            .ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                received.Value = call.Arg<CancellationToken>();
                return Task.FromResult(new SyncPreviewResult { Diffs = [] });
            });

        var controller = BuildSut(alreadyAbortedRequest: true);

        await controller.SyncExecuteAll(GoogleResourceType.Group);

        received.Value.IsCancellationRequested.Should().BeFalse();
    }

    [HumansFact]
    public async Task SyncPreview_CanWrite_IgnoresRequestToken()
    {
        var received = new Box();
        _driveSync
            .ReconcileAllAsync(SyncAction.Preview, Arg.Any<CancellationToken>(), GoogleResourceType.DriveFolder, GoogleSyncSource.ManualSync)
            .Returns(call =>
            {
                received.Value = call.Arg<CancellationToken>();
                return Task.FromResult(new SyncPreviewResult { Diffs = [] });
            });

        var controller = BuildSut(alreadyAbortedRequest: true);

        await controller.SyncPreview(GoogleResourceType.DriveFolder);

        await _driveSync.Received(1).ReconcileAllAsync(SyncAction.Preview, CancellationToken.None,
            GoogleResourceType.DriveFolder, GoogleSyncSource.ManualSync);
        received.Value.IsCancellationRequested.Should().BeFalse(
            "a preview stamps resource errors, so it is a POST and finishes once started (HUM0038)");
    }

    private Box CaptureSingleResourceToken()
    {
        var box = new Box();
        _syncService
            .SyncSingleResourceAsync(Arg.Any<Guid>(), SyncAction.Execute, Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                box.Value = call.Arg<CancellationToken>();
                return Task.FromResult(new ResourceSyncDiff());
            });
        return box;
    }

    private Box CaptureByTypeToken()
    {
        var box = new Box();
        _driveSync
            .ReconcileAllAsync(SyncAction.Execute, Arg.Any<CancellationToken>(), GoogleResourceType.DriveFolder, GoogleSyncSource.ManualSync)
            .Returns(call =>
            {
                box.Value = call.Arg<CancellationToken>();
                return Task.FromResult(new SyncPreviewResult { Diffs = [] });
            });
        return box;
    }

    private GoogleController BuildSut(bool alreadyAbortedRequest)
    {
        var controller = new GoogleController(
            _users,
            _syncService,
            _groupSync,
            _driveSync,
            _resources,
            _provisioning,
            _admin,
            Substitute.For<IGoogleService>(),
            Substitute.For<IGoogleSyncLogService>(),
            _logger);

        var aborted = new CancellationTokenSource();
        if (alreadyAbortedRequest)
            aborted.Cancel();

        var http = new DefaultHttpContext { RequestAborted = aborted.Token };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());

        return controller;
    }

    /// <summary>Mutable capture cell — <c>CancellationToken</c> cannot be a captured <c>out</c>.</summary>
    private sealed class Box
    {
        public CancellationToken Value { get; set; }
    }
}
