using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Consent.Services;

/// <summary>
/// Both templates are always-send (no <c>Category</c>): a member who hasn't signed a required document loses
/// access, so the notice isn't something to opt out of.
/// </summary>
internal sealed class ConsentEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<ConsentResource> localizer,
    ILogger<ConsentEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    public EmailMessage ReConsentsRequired(Guid userId, string userEmail, string userName, IReadOnlyList<string> documentNames, string? culture = null) =>
        Localized(culture, () =>
        {
            var subject = documentNames.Count == 1
                ? localizer["Consent_Email_ReConsentRequired_Subject_Single", documentNames[0]]
                : localizer["Consent_Email_ReConsentRequired_Subject_Multiple"].Value;
            var docsHtml = string.Join('\n', documentNames.Select(d => $"<li><strong>{WebUtility.HtmlEncode(d)}</strong></li>"));
            return new EmailMessage(userEmail, userName, userId,
                subject,
                localizer["Consent_Email_ReConsentsRequired_Body", WebUtility.HtmlEncode(userName), docsHtml, _settings.BaseUrl],
                "reconsents_required");
        });

    public EmailMessage ReConsentReminder(Guid userId, string userEmail, string userName, IReadOnlyList<string> documentNames, int daysRemaining, string? culture = null) =>
        Localized(culture, () =>
        {
            var docsHtml = string.Join('\n', documentNames.Select(d => $"<li>{WebUtility.HtmlEncode(d)}</li>"));
            return new EmailMessage(userEmail, userName, userId,
                localizer["Consent_Email_ReConsentReminder_Subject", daysRemaining],
                localizer["Consent_Email_ReConsentReminder_Body", WebUtility.HtmlEncode(userName), daysRemaining, docsHtml, _settings.BaseUrl],
                "reconsent_reminder");
        });

    private EmailMessage Localized(string? culture, Func<EmailMessage> build)
    {
        using (new CultureScope(culture, logger))
        {
            return build();
        }
    }
}
