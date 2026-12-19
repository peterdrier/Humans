using System.Security.Claims;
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
        UpdateVersionSummary,
    }

    [HumansTheory]
    [InlineData((int)VersionSummaryUpdateResult.NotFound)]
    [InlineData((int)VersionSummaryUpdateResult.Updated)]
    [InlineData((int)VersionSummaryUpdateResult.TooLong)]
    public async Task SummaryUpdates_Refusal_IsSurfaced(int outcome)
    {
        var actor = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var documents = Substitute.For<IAdminLegalDocumentService>();
        documents.UpdateVersionSummaryAsync(documentId, versionId, "Summary", CancellationToken.None)
            .Returns((VersionSummaryUpdateResult)outcome);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test")),
        };
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(actor, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = actor }, [], [], null));
        var controller = new AdminLegalDocumentsController(users, documents,
            Substitute.For<ITeamService>(), NullLogger<AdminLegalDocumentsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>()),
            Url = Substitute.For<IUrlHelper>(),
        };

        var result = await controller.UpdateVersionSummary(documentId, versionId, "Summary");

        if ((VersionSummaryUpdateResult)outcome == VersionSummaryUpdateResult.NotFound)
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
