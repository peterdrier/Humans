using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Constants;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Humans.Consent.Controllers;
using Humans.Consent.Services;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Humans.Consent.Tests.Controllers;

public sealed class AdminLegalDocumentsControllerTests
{
    public enum LegalDocumentMutation
    {
        Create,
        Edit,
        Archive,
        Sync,
        UpdateVersionSummary
    }

    [HumansTheory]
    [InlineData(LegalDocumentMutation.Create, AccountScenario.Merged)]
    [InlineData(LegalDocumentMutation.Create, AccountScenario.Missing)]
    [InlineData(LegalDocumentMutation.Edit, AccountScenario.Merged)]
    [InlineData(LegalDocumentMutation.Edit, AccountScenario.Missing)]
    [InlineData(LegalDocumentMutation.Archive, AccountScenario.Merged)]
    [InlineData(LegalDocumentMutation.Archive, AccountScenario.Missing)]
    [InlineData(LegalDocumentMutation.Sync, AccountScenario.Merged)]
    [InlineData(LegalDocumentMutation.Sync, AccountScenario.Missing)]
    [InlineData(LegalDocumentMutation.UpdateVersionSummary, AccountScenario.Merged)]
    [InlineData(LegalDocumentMutation.UpdateVersionSummary, AccountScenario.Missing)]
    public async Task DocumentMutations_ResolveTheActorBeforeCallingTheService(LegalDocumentMutation action, AccountScenario account)
    {
        var cookieId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>()).Returns(
            account == AccountScenario.Missing ? null : UserInfo.Create(new User { Id = actorId }, [], [], null));
        var documents = Substitute.For<IAdminLegalDocumentService>();
        documents.NormalizeGitHubFolderPath(Arg.Any<string?>())
            .Returns(new GitHubFolderPathNormalizationResult(true, null, null));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieId.ToString())], "test"))
        };
        var controller = new AdminLegalDocumentsController(users, documents, Substitute.For<ITeamService>(),
            NullLogger<AdminLegalDocumentsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>()
        };
        var documentId = Guid.NewGuid();
        var model = new Models.LegalDocumentEditViewModel { Id = documentId, Name = "Conduct" };
        Func<Task<IActionResult>> run = () => action switch
        {
            LegalDocumentMutation.Create => controller.CreateLegalDocument(model),
            LegalDocumentMutation.Edit => controller.EditLegalDocument(documentId, model),
            LegalDocumentMutation.Archive => controller.ArchiveLegalDocument(documentId),
            LegalDocumentMutation.Sync => controller.SyncLegalDocument(documentId),
            _ => controller.UpdateVersionSummary(documentId, Guid.NewGuid(), "Summary")
        };
        var result = await run();
        if (account == AccountScenario.Missing) result.Should().BeOfType<UnauthorizedResult>();
        var writes = documents.ReceivedCalls().Where(call =>
            !string.Equals(call.GetMethodInfo().Name, nameof(IAdminLegalDocumentService.NormalizeGitHubFolderPath), StringComparison.Ordinal));
        if (account == AccountScenario.Merged)
        {
            var arguments = writes.Should().ContainSingle().Which.GetArguments();
            arguments.OfType<Guid>().Last().Should().Be(actorId);
            arguments.OfType<CancellationToken>().Should().ContainSingle().Which.Should().Be(CancellationToken.None);
        }
        else writes.Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData((int)VersionSummaryUpdateResult.NotFound, true)]
    [InlineData((int)VersionSummaryUpdateResult.Updated, true)]
    [InlineData((int)VersionSummaryUpdateResult.TooLong, true)]
    [InlineData((int)VersionSummaryUpdateResult.TooLong, false)]
    public async Task SummaryUpdates_NoActorOrRefusal_AreSurfaced(int outcome, bool signedIn)
    {
        var actor = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var documents = Substitute.For<IAdminLegalDocumentService>();
        documents.UpdateVersionSummaryAsync(documentId, versionId, "Summary", actor, CancellationToken.None)
            .Returns((VersionSummaryUpdateResult)outcome);
        var http = new DefaultHttpContext
        {
            User = signedIn
                ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test"))
                : new ClaimsPrincipal()
        };
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actor }, [], [], null));
        var controller = new AdminLegalDocumentsController(users, documents,
            Substitute.For<ITeamService>(), NullLogger<AdminLegalDocumentsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>()
        };

        var result = await controller.UpdateVersionSummary(documentId, versionId, "Summary");

        if (!signedIn)
        {
            Assert.IsType<UnauthorizedResult>(result);
            Assert.Empty(documents.ReceivedCalls());
        }
        else if ((VersionSummaryUpdateResult)outcome == VersionSummaryUpdateResult.NotFound)
            Assert.IsType<NotFoundResult>(result);
        else
        {
            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(nameof(AdminLegalDocumentsController.EditLegalDocument), redirect.ActionName);
            Assert.Equal(documentId, redirect.RouteValues!["id"]);
            if ((VersionSummaryUpdateResult)outcome == VersionSummaryUpdateResult.TooLong)
            {
                Assert.Equal("Summary must be at most 2000 characters.", controller.TempData[TempDataKeys.ErrorMessage]);
                Assert.False(controller.TempData.ContainsKey(TempDataKeys.SuccessMessage));
            }
            else
                Assert.Equal("Version summary updated.", controller.TempData[TempDataKeys.SuccessMessage]);
        }
    }
}
