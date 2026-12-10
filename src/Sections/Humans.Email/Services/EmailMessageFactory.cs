using System.Globalization;
using System.Net;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Email.Services;

internal sealed class EmailMessageFactory(
    IStringLocalizer<EmailResource> localizer,
    ILogger<EmailMessageFactory> logger) : IEmailMessageFactory
{
    public EmailMessage FacilitatedMessage(Guid? recipientUserId, string recipientEmail, string recipientName, string senderName, string messageText, bool includeContactInfo,
        string? senderEmail, string? culture = null, string? replyTo = null)
    {
        using (new CultureScope(culture, logger))
        {
            var sanitizedMessage = SanitizedMarkdownRenderer.Render(messageText);

            var contactInfoHtml = includeContactInfo && !string.IsNullOrEmpty(senderEmail)
                ? $"<p><strong>{WebUtility.HtmlEncode(senderName)}</strong> &mdash; <a href=\"mailto:{WebUtility.HtmlEncode(senderEmail)}\">{WebUtility.HtmlEncode(senderEmail)}</a></p>"
                : $"<p><em>{WebUtility.HtmlEncode(localizer["Email_FacilitatedMessage_NoContactInfo"].Value)}</em></p>";

            return new EmailMessage(
                recipientEmail, recipientName, recipientUserId,
                localizer["Email_FacilitatedMessage_Subject", senderName],
                localizer["Email_FacilitatedMessage_Body", WebUtility.HtmlEncode(recipientName), WebUtility.HtmlEncode(senderName), sanitizedMessage, contactInfoHtml],
                "facilitated_message", MessageCategory.FacilitatedMessages,
                ReplyTo: replyTo ?? (includeContactInfo ? senderEmail : null), Culture: CultureInfo.CurrentUICulture.Name);
        }
    }
}
