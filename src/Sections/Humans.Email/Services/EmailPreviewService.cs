using System.Globalization;
using Humans.Base.Extensions;
using Humans.Email.Contracts;

namespace Humans.Email.Services;

internal sealed class EmailPreviewService(
    IEmailBodyComposer bodyComposer,
    IEnumerable<IEmailPreviewContributor> contributors) : IEmailPreviewManagement
{
    private const string PlaceholderUnsubscribeUrl = "#";

    private static readonly Dictionary<string, (string Name, string Email)> Personas = new(StringComparer.Ordinal)
    {
        ["en"] = ("Sally Smith", "sally@example.com"),
        ["es"] = ("María García", "maria@example.com"),
        ["de"] = ("Frieda Fischer", "frieda@example.com"),
        ["fr"] = ("François Dupont", "francois@example.com"),
        ["it"] = ("Giulia Rossi", "giulia@example.com"),
        ["ca"] = ("Jordi Puig", "jordi@example.com"),
        ["nl"] = ("Sanne de Vries", "sanne@example.com"),
    };

    public RenderedEmailPreview RenderSystemMessage(EmailMessage message)
    {
        if (message.Category is not null and not MessageCategory.System)
        {
            throw new InvalidOperationException(
                "Only always-send system emails can be previewed without recipient-specific send policy.");
        }

        var body = bodyComposer.Compose(message.HtmlBody, culture: message.Culture);
        return new RenderedEmailPreview(message.RecipientEmail, message.Subject, body.HtmlBody);
    }

    public RenderedEmailPreview RenderMarkdown(string subject, string? markdownBody, MessageCategory? category = null)
    {
        var bodyHtml = SanitizedMarkdownRenderer.Render(markdownBody);
        var unsubscribeUrl = category is not null && !category.Value.IsAlwaysOn()
            ? PlaceholderUnsubscribeUrl
            : null;

        var body = bodyComposer.Compose(bodyHtml, unsubscribeUrl, CultureInfo.CurrentUICulture.Name);
        return new RenderedEmailPreview(string.Empty, subject, body.HtmlBody);
    }

    public Dictionary<string, List<EmailPreviewSample>> RenderGallery()
    {
        var contributorList = contributors.ToList();
        var previews = new Dictionary<string, List<EmailPreviewSample>>(StringComparer.Ordinal);

        foreach (var culture in CultureCatalog.SupportedCultureCodes)
        {
            var (name, email) = Personas[culture];

            previews[culture] = contributorList
                .SelectMany(c => c.Samples(new EmailPreviewPersona(culture, name, email)))
                .OrderBy(item => item.Id, StringComparer.Ordinal)
                .Select(item => item with
                {
                    Message = item.Message with { HtmlBody = bodyComposer.Compose(item.Message.HtmlBody).HtmlBody }
                })
                .ToList();
        }

        return previews;
    }
}
