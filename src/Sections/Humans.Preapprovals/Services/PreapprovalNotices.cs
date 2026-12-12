using System.Globalization;
using Humans.Base.Interfaces;
using Humans.Email.Contracts;
using Humans.Base.Extensions;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;

namespace Humans.Preapprovals.Services;

/// <summary>Committed grant changes keep best-effort notices; reminder delivery must succeed before it is stamped.</summary>
internal sealed class PreapprovalNotices(
    IUserService users,
    INotificationEmitter notifications,
    INotificationAutoResolve notificationResolve,
    IEmailService email,
    PreapprovalsEmails emailFactory,
    ILogger logger) : IApplicationService
{
    private static readonly System.Resources.ResourceManager NoticeResources = new(typeof(PreapprovalsResource));

    internal static string FileBySourceKey(Guid grantId) => $"pre-grant:{grantId}";
    internal static string RequestSourceKey(Guid grantId) => $"pre-request:{grantId}";
    internal static string CorrectionSourceKey(Guid grantId, Guid reportId) => $"pre-revoked:{grantId}:{reportId}";

    internal Task ResolveCorrectionAsync(Guid grantId, Guid reportId, Guid actorUserId, CancellationToken ct) =>
        SafeAsync(() => notificationResolve.ResolveBySourceKeyAsync(
            PreapprovalsNotificationSources.PreapprovalGrantDecided, CorrectionSourceKey(grantId, reportId), actorUserId, ct),
            "resolve revoked grant", grantId);

    private static string MemberUrl(Guid programId) => $"/Preapprovals/{programId}";
    private static string ManageUrl(Guid programId) => $"/Preapprovals/Admin/{programId}";

    /// <summary>Clears the beneficiary's standing "file by" prompt (issued, released, reminders, deadline moved).</summary>
    internal Task ResolveFileByAsync(Guid grantId, Guid? actorUserId, CancellationToken ct) =>
        SafeAsync(() => notificationResolve.ResolveBySourceKeyAsync(
            PreapprovalsNotificationSources.PreapprovalFileBy, FileBySourceKey(grantId), actorUserId, ct), "resolve file-by", grantId);

    /// <summary>Clears the managers' "application received" prompt (approved, declined, dropped).</summary>
    internal Task ResolveRequestAsync(Guid grantId, Guid? actorUserId, CancellationToken ct) =>
        SafeAsync(() => notificationResolve.ResolveBySourceKeyAsync(
            PreapprovalsNotificationSources.PreapprovalApplicationReceived, RequestSourceKey(grantId), actorUserId, ct),
            "resolve application-received", grantId);

    /// <summary>Keyed by the grant, so one resolve clears every variant (issued, released, reminder, deadline moved).</summary>
    internal Task NotifyFileByAsync(GrantInfo info, string titleKey, NotificationPriority priority, CancellationToken ct,
        bool propagateFailures = false) =>
        NotifyAsync([info.BeneficiaryUserId], PreapprovalsNotificationSources.PreapprovalFileBy, NotificationClass.Actionable,
            priority, titleKey, info, "Preapprovals_Notice_FileBy_Body", MemberUrl(info.ProgramId),
            FileBySourceKey(info.Id), ct, propagateFailures: propagateFailures);

    /// <summary>Informational unless revocation affects a holding report; that prompt identifies both grant and report.</summary>
    internal Task NotifyDecidedAsync(GrantInfo info, string titleKey, string? detail, CancellationToken ct,
        decimal? previousAmount = null, Guid? holdingReportId = null) =>
        NotifyAsync([info.BeneficiaryUserId], PreapprovalsNotificationSources.PreapprovalGrantDecided,
            holdingReportId is not null
                ? NotificationClass.Actionable
                : NotificationClass.Informational,
            NotificationPriority.Normal, titleKey, info, "Preapprovals_Notice_Decided_Body",
            holdingReportId is { } reportId
                ? $"/Expenses/{reportId}"
                : MemberUrl(info.ProgramId),
            holdingReportId is { } held ? CorrectionSourceKey(info.Id, held) : null, ct, detail, previousAmount);

    /// <summary>To every manager of the program: someone applied. Resolved on decision.</summary>
    internal async Task NotifyManagersAsync(ProgramInfo program, GrantInfo info, CancellationToken ct)
    {
        var applicant = await users.GetUserInfoAsync(info.BeneficiaryUserId, ct);
        await NotifyAsync(program.ManagerUserIds, PreapprovalsNotificationSources.PreapprovalApplicationReceived,
            NotificationClass.Actionable, NotificationPriority.Normal, "Preapprovals_Notice_ApplicationReceived",
            info, "Preapprovals_Notice_ApplicationReceived_Body", ManageUrl(info.ProgramId),
            RequestSourceKey(info.Id), ct, detail: applicant?.BurnerName ?? "A member");
    }

    private async Task NotifyAsync(
        IReadOnlyList<Guid> recipientUserIds, NotificationSourceDefinition source, NotificationClass notificationClass,
        NotificationPriority priority, string titleKey, GrantInfo info, string bodyKey, string actionUrl,
        string? sourceKey, CancellationToken ct, string? detail = null, decimal? previousAmount = null,
        bool propagateFailures = false)
    {
        if (recipientUserIds.Count == 0) return;
        try
        {
            var people = await users.GetUserInfosAsync(recipientUserIds, ct);
            // In-app notices are keyed by user id: deliver to the live id the read resolved to.
            var recipients = recipientUserIds.Select(id =>
            {
                var person = people.GetValueOrDefault(id);
                var language = person?.PreferredLanguage;
                return (Id: person?.Id ?? id, Language: language.IsSupportedCultureCode() ? language! : CultureCatalog.DefaultCultureCode);
            }).DistinctBy(person => person.Id);
            foreach (var group in recipients.GroupBy(person => person.Language, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var culture = CultureInfo.GetCultureInfo(group.Key);
                    using var cultureScope = new CultureScope(culture.Name, logger);
                    var title = $"{NoticeResources.GetString(titleKey, culture)}: {info.ProgramName}";
                    var body = string.Format(culture, NoticeResources.GetString(bodyKey, culture) ?? bodyKey,
                        info.ProgramName, info.Label ?? "", info.MaxAmount.ToEuro(), info.ClaimBy.ToDate(),
                        previousAmount?.ToEuro() ?? detail ?? "");
                    await notifications.SendAsync(source, notificationClass, priority, title,
                        group.Select(person => person.Id).ToList(), body.Trim(),
                        actionUrl: actionUrl, sourceKey: sourceKey, cancellationToken: ct);
                }
                catch (Exception ex) when (!propagateFailures && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
                {
                    logger.LogError(ex, "Failed to send the pre-approval {Title} notice for grant {GrantId} in {Language}",
                        titleKey, info.Id, group.Key);
                }
            }
        }
        catch (Exception ex) when (!propagateFailures && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            logger.LogError(ex, "Failed to send the pre-approval {Title} notice for grant {GrantId}", titleKey, info.Id);
        }
    }

    internal Task EmailAsync(GrantInfo info, PreapprovalNoticeKind kind, string? detail, CancellationToken ct,
        decimal? previousAmount = null, bool propagateFailures = false) =>
        EmailAsync([info.BeneficiaryUserId], info, kind, detail, MemberUrl(info.ProgramId), ct, previousAmount, propagateFailures);

    /// <summary>One email per manager: who applied and for what.</summary>
    internal async Task EmailManagersAsync(ProgramInfo program, GrantInfo info, CancellationToken ct)
    {
        var applicant = await users.GetUserInfoAsync(info.BeneficiaryUserId, ct);
        var detail = applicant?.BurnerName ?? "A member";
        if (!string.IsNullOrEmpty(info.ApplicationNote)) detail += ": " + info.ApplicationNote;
        await EmailAsync(program.ManagerUserIds, info, PreapprovalNoticeKind.ApplicationReceived, detail,
            ManageUrl(info.ProgramId), ct);
    }

    private async Task EmailAsync(
        IReadOnlyList<Guid> recipientUserIds, GrantInfo info, PreapprovalNoticeKind kind, string? detail,
        string url, CancellationToken ct, decimal? previousAmount = null, bool propagateFailures = false)
    {
        var ids = recipientUserIds.Distinct().ToList();
        if (ids.Count == 0) return;
        try
        {
            var infos = await users.GetUserInfosAsync(ids, ct);
            var recipients = ids.Select(id => (Id: id, Person: infos.GetValueOrDefault(id)))
                .DistinctBy(recipient => recipient.Person?.Id ?? recipient.Id);
            foreach (var (id, person) in recipients)
            {
                try
                {
                    var address = person?.Email;
                    if (string.IsNullOrWhiteSpace(address))
                    {
                        logger.LogWarning("Skipping pre-approval {Kind} email for {UserId} on grant {GrantId}: no effective email",
                            kind, id, info.Id);
                        continue;
                    }
                    var language = person?.PreferredLanguage;
                    await email.SendAsync(emailFactory.Notice(new PreapprovalNoticeRequest(
                        person?.Id ?? id, address, person?.BurnerName, kind, info.ProgramName, info.Label, info.MaxAmount, info.ClaimBy,
                        url, detail, language.IsSupportedCultureCode() ? language : CultureCatalog.DefaultCultureCode, previousAmount)), ct);
                }
                catch (Exception ex) when (!propagateFailures && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
                {
                    logger.LogError(ex, "Failed to queue the pre-approval {Kind} email for grant {GrantId} recipient {UserId}",
                        kind, info.Id, id);
                }
            }
        }
        catch (Exception ex) when (!propagateFailures && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            logger.LogError(ex, "Failed to queue the pre-approval {Kind} email for grant {GrantId}", kind, info.Id);
        }
    }

    internal async Task SafeAsync(Func<Task> action, string what, Guid grantId)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to {What} for pre-approval grant {GrantId}", what, grantId);
        }
    }
}
