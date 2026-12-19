using System.Globalization;
using System.Net;
using System.Text.Json;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Preapprovals.Services;

internal sealed class PreapprovalsEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<PreapprovalsResource> localizer,
    ILogger<PreapprovalsEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    public EmailMessage Notice(PreapprovalNoticeRequest request)
    {
        using (new CultureScope(request.Culture, logger))
        {
            var greeting = string.IsNullOrEmpty(request.RecipientName)
                ? localizer["Preapprovals_Email_Greeting_Generic"].Value
                : localizer["Preapprovals_Email_Greeting_Named", WebUtility.HtmlEncode(request.RecipientName)];
            // Subjects are plain text, bodies are HTML: two forms of the same name.
            var program = request.ProgramName;
            var programHtml = WebUtility.HtmlEncode(request.ProgramName);
            var label = string.IsNullOrEmpty(request.Label) ? "" : localizer["Preapprovals_Email_LabelLine", WebUtility.HtmlEncode(request.Label)];
            var amount = request.Amount.ToEuro();
            var previousAmount = request.PreviousAmount.ToEuro();
            var date = request.ClaimBy.ToDate();
            var url = $"{_settings.BaseUrl.TrimEnd('/')}/{request.Url.TrimStart('/')}";
            var detail = string.IsNullOrEmpty(request.Detail) ? "" : localizer["Preapprovals_Email_DetailLine", WebUtility.HtmlEncode(request.Detail)];

            var (subject, body) = request.Kind switch
            {
                PreapprovalNoticeKind.Issued => (
                    localizer["Preapprovals_Email_Issued_Subject", program],
                    localizer["Preapprovals_Email_Issued_Body", greeting, programHtml, label, amount, date, url]),
                PreapprovalNoticeKind.Declined => (
                    localizer["Preapprovals_Email_Declined_Subject", program],
                    localizer["Preapprovals_Email_Declined_Body", greeting, programHtml, detail, url]),
                PreapprovalNoticeKind.ApplicationReceived => (
                    localizer["Preapprovals_Email_ApplicationReceived_Subject", program],
                    localizer["Preapprovals_Email_ApplicationReceived_Body", greeting, programHtml, detail, amount, url]),
                PreapprovalNoticeKind.DeadlineReminder => (
                    localizer["Preapprovals_Email_DeadlineReminder_Subject", program, date],
                    localizer["Preapprovals_Email_DeadlineReminder_Body", greeting, programHtml, label, amount, date, url]),
                PreapprovalNoticeKind.AmountChanged => (
                    localizer["Preapprovals_Email_AmountChanged_Subject", program],
                    localizer["Preapprovals_Email_AmountChanged_Body", greeting, programHtml, label, previousAmount, amount, url]),
                PreapprovalNoticeKind.Revoked => (
                    localizer["Preapprovals_Email_Revoked_Subject", program],
                    localizer["Preapprovals_Email_Revoked_Body", greeting, programHtml, label, amount, detail, url]),
                PreapprovalNoticeKind.DeadlineChanged => (
                    localizer["Preapprovals_Email_DeadlineChanged_Subject", program, date],
                    localizer["Preapprovals_Email_DeadlineChanged_Body", greeting, programHtml, label, amount, date, url]),
                _ => throw new InvalidOperationException($"Notice does not support kind {request.Kind}"),
            };

            var templateName = $"preapproval_{JsonNamingPolicy.SnakeCaseLower.ConvertName(request.Kind.ToString())}";
            return new EmailMessage(request.RecipientEmail, request.RecipientName, request.RecipientUserId, subject, body,
                templateName, MessageCategory.System, Culture: CultureInfo.CurrentUICulture.Name);
        }
    }
}
