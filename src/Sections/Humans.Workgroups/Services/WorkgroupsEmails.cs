using System.Globalization;
using System.Net;
using System.Text.Json;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Workgroups.Services;

internal sealed class WorkgroupsEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<WorkgroupsResource> localizer,
    ILogger<WorkgroupsEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    public EmailMessage WorkgroupNotice(WorkgroupNoticeRequest request)
    {
        using (new CultureScope(request.Culture, logger))
        {
            var greeting = string.IsNullOrEmpty(request.RecipientName)
                ? localizer["Workgroups_Email_WorkgroupNotice_Greeting_Generic"].Value
                : localizer["Workgroups_Email_WorkgroupNotice_Greeting_Named", WebUtility.HtmlEncode(request.RecipientName)];
            // Subjects are plain text, bodies HTML: encoding once for both would put "Health &amp; Safety" in the subject.
            var name = request.WorkgroupName;
            var nameHtml = WebUtility.HtmlEncode(request.WorkgroupName);
            var url = $"{_settings.BaseUrl}/Workgroups/{request.WorkgroupSlug}";
            var detail = WebUtility.HtmlEncode(request.Detail ?? "");

            string ReasonLine() => string.IsNullOrEmpty(request.Detail)
                ? ""
                : localizer["Workgroups_Email_ReasonLine", detail];

            var templateName = $"workgroup_notice_{JsonNamingPolicy.SnakeCaseLower.ConvertName(request.Kind.ToString())}";
            var resourcePrefix = $"Workgroups_Email_WorkgroupNotice_{request.Kind}";
            var subject = localizer[$"{resourcePrefix}_Subject", name];
            object[] bodyArguments = request.Kind switch
            {
                WorkgroupNoticeKind.Refused or WorkgroupNoticeKind.Withdrawn => [greeting, nameHtml, ReasonLine(), url],
                WorkgroupNoticeKind.DormancyInquiry or WorkgroupNoticeKind.Delivered or WorkgroupNoticeKind.DispositionRecorded =>
                    [greeting, nameHtml, detail, url],
                _ => [greeting, nameHtml, url],
            };
            var body = localizer[$"{resourcePrefix}_Body", bodyArguments];

            return new EmailMessage(request.RecipientEmail, request.RecipientName, request.RecipientUserId, subject, body,
                templateName, MessageCategory.Governance, Culture: CultureInfo.CurrentUICulture.Name);
        }
    }
}
