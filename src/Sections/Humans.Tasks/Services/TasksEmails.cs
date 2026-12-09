using System.Globalization;
using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Tasks.Services;

/// <summary>
/// The two emails Tasks sends: a manager's answer to a request. Pure: no I/O. Copy renders in the recipient's culture
/// inside a <see cref="CultureScope"/> (memory/architecture/email-templates-live-in-sender.md).
/// </summary>
internal sealed class TasksEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<TasksResource> localizer,
    ILogger<TasksEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    public EmailMessage RequestApproved(TaskAnswerEmail request)
    {
        return Localized(request.Culture, () => new EmailMessage(
            request.RecipientEmail, request.RecipientName, request.RecipientUserId,
            localizer["Tasks_Email_RequestApproved_Subject", request.TaskTitle].Value,
            localizer["Tasks_Email_RequestApproved_Body",
                Greeting(request.RecipientName), WebUtility.HtmlEncode(request.TaskTitle), WebUtility.HtmlEncode(request.TeamName), TaskUrl(request)].Value,
            "task_request_approved", MessageCategory.VolunteerUpdates));
    }

    public EmailMessage RequestDeclined(TaskAnswerEmail request)
    {
        return Localized(request.Culture, () => new EmailMessage(
            request.RecipientEmail, request.RecipientName, request.RecipientUserId,
            localizer["Tasks_Email_RequestDeclined_Subject", request.TaskTitle].Value,
            localizer["Tasks_Email_RequestDeclined_Body",
                Greeting(request.RecipientName), WebUtility.HtmlEncode(request.TaskTitle), WebUtility.HtmlEncode(request.TeamName),
                ReasonLine(request.Reason), TaskUrl(request)].Value,
            "task_request_declined", MessageCategory.VolunteerUpdates));
    }

    private string Greeting(string recipientName) => localizer["Tasks_Email_Greeting", WebUtility.HtmlEncode(recipientName)].Value;

    /// <summary>Nothing when the manager gave no reason.</summary>
    private string ReasonLine(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? string.Empty : localizer["Tasks_Email_ReasonLine", WebUtility.HtmlEncode(reason)].Value;

    private string TaskUrl(TaskAnswerEmail request) => $"{_settings.BaseUrl}/Tasks/{request.TaskId}";

    private EmailMessage Localized(string? culture, Func<EmailMessage> build)
    {
        using (new CultureScope(culture, logger))
        {
            return build() with { Culture = CultureInfo.CurrentUICulture.Name };
        }
    }
}

/// <summary>
/// What an answer email is built from. <paramref name="Reason"/> is a decline's optional free text and is never stored.
/// </summary>
internal sealed record TaskAnswerEmail(
    Guid RecipientUserId,
    string RecipientEmail,
    string RecipientName,
    Guid TaskId,
    string TaskTitle,
    string TeamName,
    string? Reason = null,
    string? Culture = null);
