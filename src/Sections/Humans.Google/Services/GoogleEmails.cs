using System.Net;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Google.Services;

/// <summary>Pure: no I/O. Renders in the recipient's culture inside a <see cref="CultureScope"/>.</summary>
internal sealed class GoogleEmails(
    IStringLocalizer<GoogleResource> localizer,
    ILogger<GoogleEmails> logger)
{
    internal const string WorkspaceCredentialsTemplate = "workspace_credentials";

    /// <summary>Urgent: the member cannot sign in to the new account until it arrives.</summary>
    public EmailMessage WorkspaceCredentials(Guid userId, string recoveryEmail, string userName, string workspaceEmail, string tempPassword, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            recoveryEmail, userName, userId,
            localizer["Google_Email_WorkspaceCredentials_Subject"].Value,
            localizer["Google_Email_WorkspaceCredentials_Body", WebUtility.HtmlEncode(userName), WebUtility.HtmlEncode(workspaceEmail), WebUtility.HtmlEncode(tempPassword)],
            WorkspaceCredentialsTemplate, Urgent: true));

    public EmailMessage GoogleGroupRemovalLossOfAccess(Guid userId, string removedEmail, string userName, string groupName, string groupEmail, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            removedEmail, userName, userId,
            localizer["Google_Email_GoogleGroupRemoval_LossOfAccess_Subject", groupEmail],
            localizer["Google_Email_GoogleGroupRemoval_LossOfAccess_Body",
                WebUtility.HtmlEncode(userName), WebUtility.HtmlEncode(groupName), WebUtility.HtmlEncode(groupEmail)],
            "google_group_removal_loss_of_access", MessageCategory.System));

    public EmailMessage GoogleDriveRemovalLossOfAccess(Guid userId, string removedEmail, string userName, string folderName, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            removedEmail, userName, userId,
            localizer["Google_Email_GoogleDriveRemoval_LossOfAccess_Subject", folderName],
            localizer["Google_Email_GoogleDriveRemoval_LossOfAccess_Body",
                WebUtility.HtmlEncode(userName), WebUtility.HtmlEncode(folderName)],
            "google_drive_removal_loss_of_access", MessageCategory.System));

    public EmailMessage GoogleAccessRemovalSecondaryCleanup(Guid userId, string removedEmail, string userName, string currentGoogleEmail, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            removedEmail, userName, userId,
            localizer["Google_Email_GoogleAccessRemoval_SecondaryCleanup_Subject", removedEmail],
            localizer["Google_Email_GoogleAccessRemoval_SecondaryCleanup_Body",
                WebUtility.HtmlEncode(userName), WebUtility.HtmlEncode(removedEmail), WebUtility.HtmlEncode(currentGoogleEmail)],
            "google_access_removal_secondary_cleanup", MessageCategory.System));

    private EmailMessage Localized(string? culture, Func<EmailMessage> build)
    {
        using (new CultureScope(culture, logger))
        {
            return build();
        }
    }
}
