using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Issues.Services;

/// <summary>Rendered in the recipient's culture. Pure: no I/O.</summary>
internal sealed class IssuesEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<IssuesResource> localizer,
    ILogger<IssuesEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    public EmailMessage IssueComment(Guid userId, string to, string displayName, string issueTitle, string commentContent, string issueLink, string preferredLanguage)
    {
        using var culture = new CultureScope(preferredLanguage, logger);
        return new EmailMessage(
            to, displayName, userId,
            localizer["Issues_Email_IssueComment_Subject", issueTitle],
            localizer["Issues_Email_IssueComment_Body", WebUtility.HtmlEncode(displayName), WebUtility.HtmlEncode(issueTitle),
                SanitizedMarkdownRenderer.Render(commentContent), WebUtility.HtmlEncode(AbsoluteUrl(issueLink))],
            "issue_comment", MessageCategory.System);
    }

    /// <summary>
    /// Webmail has no Humans origin, so a root-relative link would resolve against the reader's host. Absolute links
    /// pass through.
    /// </summary>
    private string AbsoluteUrl(string issueLink) =>
        issueLink.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? issueLink
            : $"{_settings.BaseUrl.TrimEnd('/')}{(issueLink.StartsWith('/') ? "" : "/")}{issueLink}";
}
