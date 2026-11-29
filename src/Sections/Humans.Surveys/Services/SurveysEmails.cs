using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Surveys.Services;

/// <summary>Rendered in the recipient's culture. Pure: no I/O.</summary>
internal sealed class SurveysEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<SurveysResource> localizer,
    ILogger<SurveysEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    /// <summary>
    /// Survey invitation — operational (System category, always-send).
    /// <paramref name="answerToken"/> is the invite token; the URL is built here.
    /// Blank custom copy retains the standard localized wording.
    /// <paramref name="publicSlug"/>, when the survey has one, adds the shareable link.
    /// </summary>
    public EmailMessage SurveyInvitation(
        Guid userId,
        string userEmail,
        string userName,
        string surveyTitle,
        string answerToken,
        string? culture = null,
        string? customSubject = null,
        string? customMessage = null,
        string? publicSlug = null)
        => Localized(culture, () =>
        {
            var subject = string.IsNullOrWhiteSpace(customSubject)
                ? localizer["Surveys_Email_SurveyInvitation_Subject", surveyTitle]
                : customSubject.Trim();
            var messageHtml = string.IsNullOrWhiteSpace(customMessage)
                ? $"<p>{localizer["Surveys_Email_SurveyInvitation_DefaultMessage", Encode(surveyTitle)]}</p>"
                : SanitizedMarkdownRenderer.Render(customMessage.Trim());

            return new EmailMessage(userEmail, userName, userId,
                subject,
                localizer["Surveys_Email_SurveyInvitation_Body",
                    Encode(userName),
                    Encode(surveyTitle),
                    AnswerUrl(answerToken),
                    messageHtml,
                    PersonalLinkNotice(publicSlug)],
                "survey_invitation", MessageCategory.System);
        });

    /// <summary>Survey reminder — single nudge for an unfinished invitation (System category).</summary>
    public EmailMessage SurveyReminder(Guid userId, string userEmail, string userName, string surveyTitle, string answerToken, string? culture = null, string? publicSlug = null)
        => Localized(culture, () => new EmailMessage(userEmail, userName, userId,
            localizer["Surveys_Email_SurveyReminder_Subject", surveyTitle],
            localizer["Surveys_Email_SurveyReminder_Body", Encode(userName), Encode(surveyTitle), AnswerUrl(answerToken),
                PersonalLinkNotice(publicSlug)],
            "survey_reminder", MessageCategory.System));

    /// <summary>
    /// Webmail has no Humans origin, so the answering wizard is linked absolutely; the token
    /// is escaped because it travels in the query string.
    /// </summary>
    private string AnswerUrl(string token)
        => $"{_settings.BaseUrl.TrimEnd('/')}/Survey/Answer?t={Uri.EscapeDataString(token)}";

    /// <summary>
    /// The answer link identifies its invitee, so a forwarded one answers as them. A survey with
    /// a public slug also offers the link that is safe to pass on.
    /// </summary>
    private string PersonalLinkNotice(string? publicSlug)
    {
        var notice = localizer["Surveys_Email_PersonalLink"].Value;
        if (!string.IsNullOrWhiteSpace(publicSlug))
        {
            var shareUrl = $"{_settings.BaseUrl.TrimEnd('/')}/Survey/{Uri.EscapeDataString(publicSlug)}";
            notice += " " + localizer["Surveys_Email_ShareLink", shareUrl];
        }
        return $"<p><small>{notice}</small></p>";
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private EmailMessage Localized(string? culture, Func<EmailMessage> build)
    {
        using (new CultureScope(culture, logger))
        {
            return build();
        }
    }
}
