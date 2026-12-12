using Humans.Consent.Contracts;
using Humans.Consent.Controllers;
using Humans.Consent.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NSubstitute;
using Xunit;

namespace Humans.Consent.Tests.Controllers;

public sealed class LegalControllerTests
{
    [HumansFact]
    public async Task Index_WhenContentIsUnavailable_UsesLocalizedEmptyMessage()
    {
        var documents = Substitute.For<ILegalDocumentService>();
        documents.GetAvailableDocuments().Returns(
            new[] { new LegalDocumentDefinition("statutes", "Estatutos", "ESTATUTOS") });
        documents.GetDocumentContentAsync("statutes", Arg.Any<CancellationToken>()).Returns(new Dictionary<string, string>(StringComparer.Ordinal));
        var localizer = Substitute.For<IStringLocalizer<ConsentResource>>().AddFormatting();
        localizer["Consent_Review_ContentNotAvailable"].Returns(
            new LocalizedString("Consent_Review_ContentNotAvailable", "Contenido no disponible."));
        localizer["Consent_LegalDocument_Estatutos"].Returns(
            new LocalizedString("Consent_LegalDocument_Estatutos", "Estatutos"));
        var controller = new LegalController(documents, localizer)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };

        var result = Assert.IsType<ViewResult>(await controller.Index(null));
        var model = Assert.IsType<LegalPageViewModel>(result.Model);

        Assert.Equal("Contenido no disponible.", model.DocumentContent.EmptyMessage);
        Assert.Equal("Estatutos", model.CurrentDocumentName);
        await documents.Received(1).GetDocumentContentAsync("statutes", Arg.Any<CancellationToken>());
    }
}
