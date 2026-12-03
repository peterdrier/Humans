using System.Globalization;
using System.Net;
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
        ArgumentNullException.ThrowIfNull(request);

        using (new CultureScope(request.Culture, logger))
        {
            var greeting = string.IsNullOrEmpty(request.RecipientName)
                ? L("Workgroups_Email_WorkgroupNotice_Greeting_Generic")
                : localizer["Workgroups_Email_WorkgroupNotice_Greeting_Named", Encode(request.RecipientName)];
            // Subjects are plain text, bodies HTML: encoding once for both would put "Health &amp; Safety" in the subject.
            var name = request.WorkgroupName;
            var nameHtml = Encode(request.WorkgroupName);
            var url = $"{_settings.BaseUrl}/Workgroups/{request.WorkgroupSlug}";
            var detail = Encode(request.Detail ?? "");

            string ReasonLine() => string.IsNullOrEmpty(request.Detail)
                ? ""
                : localizer["Workgroups_Email_ReasonLine", detail];

            var templateName = request.Kind switch
            {
                WorkgroupNoticeKind.Applied => "workgroup_notice_applied",
                WorkgroupNoticeKind.Referred => "workgroup_notice_referred",
                WorkgroupNoticeKind.Registered => "workgroup_notice_registered",
                WorkgroupNoticeKind.Refused => "workgroup_notice_refused",
                WorkgroupNoticeKind.Withdrawn => "workgroup_notice_withdrawn",
                WorkgroupNoticeKind.Ended => "workgroup_notice_ended",
                WorkgroupNoticeKind.Reactivated => "workgroup_notice_reactivated",
                WorkgroupNoticeKind.CoordinatorsChanged => "workgroup_notice_coordinators_changed",
                WorkgroupNoticeKind.DormancyInquiry => "workgroup_notice_dormancy_inquiry",
                WorkgroupNoticeKind.Delivered => "workgroup_notice_delivered",
                WorkgroupNoticeKind.DispositionRecorded => "workgroup_notice_disposition_recorded",
                _ => throw new InvalidOperationException(
                    $"WorkgroupNotice does not support kind {request.Kind}")
            };
            var resourcePrefix = $"Workgroups_Email_WorkgroupNotice_{request.Kind}";
            var subject = localizer[$"{resourcePrefix}_Subject", name];
            object[] bodyArguments = request.Kind switch
            {
                WorkgroupNoticeKind.Refused or WorkgroupNoticeKind.Withdrawn => [greeting, nameHtml, ReasonLine(), url],
                WorkgroupNoticeKind.DormancyInquiry or WorkgroupNoticeKind.Delivered or WorkgroupNoticeKind.DispositionRecorded =>
                    [greeting, nameHtml, detail, url],
                _ => [greeting, nameHtml, url]
            };
            var body = localizer[$"{resourcePrefix}_Body", bodyArguments];

            return new EmailMessage(request.RecipientEmail, request.RecipientName, request.RecipientUserId, subject, body,
                templateName, MessageCategory.Governance, Culture: CultureInfo.CurrentUICulture.Name);
        }
    }

    private string L(string key) => localizer[key].Value;

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
