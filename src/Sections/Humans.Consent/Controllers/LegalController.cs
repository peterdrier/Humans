using Humans.Consent.Contracts;
using Humans.Base.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

using Humans.Base.Models;
using Humans.Consent.Models;

namespace Humans.Consent.Controllers;

[Route("Legal")]
[AllowAnonymous]
internal sealed class LegalController(
    ILegalDocumentService legalDocService,
    IStringLocalizer<ConsentResource> localizer) : Controller
{
    [HttpGet("{slug?}")]
    public async Task<IActionResult> Index(string? slug)
    {
        var documents = legalDocService.GetAvailableDocuments();
        if (documents.Count == 0)
            return NotFound();

        var currentDoc = slug is not null
            ? documents.FirstOrDefault(d => string.Equals(d.Slug, slug, StringComparison.OrdinalIgnoreCase))
            : documents[0];

        if (currentDoc is null)
            return NotFound();

        var content = await legalDocService.GetDocumentContentAsync(currentDoc.Slug);
        var orderedContent = content.OrderByDisplayLanguage(canonicalFirst: true).ToList();
        var defaultLang = content.GetDefaultDocumentLanguage();

        // RepoFolder doubles as the resource key suffix.
        var documentName = localizer["Consent_LegalDocument_" + currentDoc.RepoFolder].Value;

        var viewModel = new LegalPageViewModel
        {
            AllDocuments = documents,
            CurrentSlug = currentDoc.Slug,
            CurrentDocumentName = documentName,
            DocumentContent = new TabbedMarkdownDocumentsViewModel
            {
                Documents = orderedContent,
                DefaultLanguage = defaultLang,
                TabsId = "legal-tabs",
                ContentId = "legal-tabs-content",
                ContentCssClass = "tab-content p-4",
                EmptyMessage = localizer["Consent_Review_ContentNotAvailable"].Value,
                UseLegalLanguageLabels = true,
            },
        };

        ViewData["Title"] = documentName;
        return View(viewModel);
    }
}
