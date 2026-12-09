using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Humans.Onboarding.Services;

internal sealed class OnboardingEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<OnboardingResource> localizer,
    ILogger<OnboardingEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    public EmailMessage SignupRejected(Guid userId, string userEmail, string userName, string? reason, string? culture = null)
    {
        using var cultureScope = new CultureScope(culture, logger);
        return new EmailMessage(
            userEmail, userName, userId,
            localizer["Onboarding_Email_SignupRejected_Subject"].Value,
            localizer["Onboarding_Email_SignupRejected_Body", WebUtility.HtmlEncode(userName), ReasonLine(reason), _settings.AdminAddress],
            "signup_rejected", MessageCategory.System);
    }

    private string ReasonLine(string? reason) =>
        string.IsNullOrEmpty(reason) ? "" : localizer["Onboarding_Email_ReasonLine", WebUtility.HtmlEncode(reason)];
}
