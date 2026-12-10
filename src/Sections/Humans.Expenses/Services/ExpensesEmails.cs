using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Expenses.Services;

/// <summary>Pure: no I/O, no persistence.</summary>
internal sealed class ExpensesEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<ExpensesResource> localizer,
    ILogger<ExpensesEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    /// <summary><paramref name="ibanMasked"/> is already masked: the raw IBAN never leaves the section.</summary>
    public EmailMessage ReportApproved(
        Guid userId, string userEmail, string userName, Guid reportId, decimal payable, string ibanMasked,
        string? culture = null) =>
        Localized(culture, () => new EmailMessage(
            userEmail, userName, userId,
            localizer["Expenses_Email_Approved_Subject"].Value,
            localizer["Expenses_Email_Approved_Body",
                WebUtility.HtmlEncode(userName), payable.ToEuro(), WebUtility.HtmlEncode(ibanMasked),
                $"{_settings.BaseUrl.TrimEnd('/')}/Expenses/{reportId}"],
            "expense_approved", MessageCategory.System));

    private EmailMessage Localized(string? culture, Func<EmailMessage> build)
    {
        using (new CultureScope(culture, logger))
        {
            return build();
        }
    }
}
