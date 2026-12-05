using Humans.Google.Domain;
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
/// A dependency's cancellation on a Google admin page is a failure: logged at Error, shown as a redirect.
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

    [HumansFact]
    public async Task CheckGroupSettings_DependencyCancellation_Redirects()
    {
        var controller = BuildSut();
        var failure = new OperationCanceledException();
        _syncService.CheckGroupSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<GroupSettingsDriftResult>(failure));

        (await controller.CheckGroupSettings()).Should().BeOfType<RedirectToActionResult>()
            .Which.ActionName.Should().Be(nameof(GoogleController.Index));
        controller.TempData.ContainsKey(Base.Constants.TempDataKeys.GroupSettingsResult).Should().BeFalse();
        var args = _logger.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        args[0].Should().Be(LogLevel.Error);
        args[3].Should().BeSameAs(failure);
    }

    [HumansFact]
    public async Task CheckEmailRenames_DependencyCancellation_Redirects()
    {
        var controller = BuildSut();
        var failure = new OperationCanceledException();
        _admin.DetectEmailRenamesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<EmailRenameDetectionResult>(failure));

        (await controller.CheckEmailRenames()).Should().BeOfType<RedirectToActionResult>()
            .Which.ActionName.Should().Be(nameof(GoogleController.Index));
        controller.TempData.ContainsKey(Base.Constants.TempDataKeys.EmailRenameResult).Should().BeFalse();
        var args = _logger.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        args[0].Should().Be(LogLevel.Error);
        args[3].Should().BeSameAs(failure);
    }

    [HumansFact]
    public async Task AllGroups_DependencyCancellation_Redirects()
    {
        var controller = BuildSut();
        var failure = new OperationCanceledException();
        _syncService.GetAllDomainGroupsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<AllGroupsResult>(failure));

        (await controller.AllGroups()).Should().BeOfType<RedirectToActionResult>()
            .Which.ActionName.Should().Be(nameof(GoogleController.Index));
        var args = _logger.ReceivedCalls().Should().ContainSingle().Subject.GetArguments();
        args[0].Should().Be(LogLevel.Error);
        args[3].Should().BeSameAs(failure);
    }

    [HumansFact]
    public async Task Accounts_UnorderedAccounts_SortsEmails()
    {
        var controller = BuildSut();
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

    private GoogleController BuildSut()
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

        var http = new DefaultHttpContext();
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());

        return controller;
    }
}
