using System.Collections.Concurrent;
using DnsClient;
using DnsClient.Protocol;
using Humans.Audit.Contracts;
using Humans.Base.Helpers;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Users.Services;

internal sealed class EmailProblemsService(
    IUserEmailService userEmailService,
    IUserManagement userService,
    IAuditLogService audit,
    IClock clock,
    ILookupClient dns,
    ILogger<EmailProblemsService> logger)
    : IEmailProblemsService
{
    public async Task<EmailProblemsReport> ScanAsync(CancellationToken ct = default)
    {
        var problems = new List<EmailProblem>();

        var allInfos = await userService.GetAllUserInfosAsync(ct).ConfigureAwait(false);

        // Tombstones' sentinel emails yield only false positives, so the profile and legacy scans
        // skip them. The orphan-email and ghost-login scans deliberately don't: a row still pointing
        // at a tombstone is leftover data an admin can only clean up here.
        var profiled = allInfos.Where(i => i.Profile is not null && !i.IsTombstone).ToList();

        foreach (var p in profiled)
        {
            var emails = p.UserEmails;

            if (emails.Count(e => e.IsPrimary) > 1)
                problems.Add(new EmailProblem(
                    EmailProblemKind.MultipleIsPrimary, p.Id, null, null, null));

            if (emails.Any(e => e.IsVerified) && !emails.Any(e => e.IsPrimary))
                problems.Add(new EmailProblem(
                    EmailProblemKind.ZeroIsPrimary, p.Id, null, null, null));

            foreach (var unverified in emails.Where(e => !e.IsVerified))
            {
                problems.Add(new EmailProblem(
                    EmailProblemKind.Unverified, p.Id, null,
                    unverified.Id, unverified.Email));
            }
        }

        var orphans = await userEmailService.GetOrphanUserEmailsAsync(ct);
        foreach (var o in orphans)
        {
            problems.Add(new EmailProblem(
                EmailProblemKind.OrphanUserEmail, o.UserId, null, o.EmailId, o.Email));
        }

        var ghosts = await userService.GetLoginUsersWithoutEmailsAsync(ct);
        foreach (var ghostId in ghosts)
        {
            problems.Add(new EmailProblem(
                EmailProblemKind.GhostExternalLogins, ghostId, null, null, null));
        }

        foreach (var (info, legacy) in GetUnmatchedLegacyEmails(allInfos))
        {
            problems.Add(new EmailProblem(
                EmailProblemKind.LegacyIdentityEmailNotInUserEmails,
                info.Id, null, null, legacy));
        }

        return new EmailProblemsReport(clock.GetCurrentInstant(), problems);
    }

    public async Task<IReadOnlyList<EmailProblem>> CheckMailDomainsAsync(CancellationToken ct = default)
    {
        var allInfos = await userService.GetAllUserInfosAsync(ct).ConfigureAwait(false);
        var addresses = allInfos
            .Where(i => !i.IsTombstone)
            .SelectMany(i => i.UserEmails.Select(e => (UserId: i.Id, EmailId: e.Id, e.Email, Domain: DomainOf(e.Email))))
            .Where(a => a.Domain.Length > 0)
            .ToList();

        var statuses = new ConcurrentDictionary<string, EmailProblemKind?>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(
            addresses.Select(a => a.Domain).Distinct(StringComparer.Ordinal),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct },
            async (domain, token) => statuses[domain] = await CheckDomainAsync(domain, token));

        return
        [
            .. addresses
                .Where(a => statuses[a.Domain] is not null)
                .Select(a => new EmailProblem(statuses[a.Domain]!.Value, a.UserId, null, a.EmailId, a.Email))
        ];
    }

    private static string DomainOf(string email)
    {
        var at = email.LastIndexOf('@');
        return at < 0 ? "" : email[(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant();
    }

    // RFC 5321 §5.1: with no MX record, mail goes to the domain's own A/AAAA address.
    // RFC 7505: a lone MX of "." says the domain takes no mail.
    private async Task<EmailProblemKind?> CheckDomainAsync(string domain, CancellationToken ct)
    {
        try
        {
            var mx = await dns.QueryAsync(domain, QueryType.MX, cancellationToken: ct);
            if (mx.Header.ResponseCode == DnsHeaderResponseCode.NotExistentDomain)
                return EmailProblemKind.DomainNotFound;
            if (mx.HasError)
                return EmailProblemKind.DomainLookupFailed;

            var exchanges = mx.Answers.MxRecords().ToList();
            if (exchanges.Count > 0)
                return exchanges.All(r => string.Equals(r.Exchange.Value, ".", StringComparison.Ordinal)) ? EmailProblemKind.DomainHasNoMailServer : null;

            foreach (var type in new[] { QueryType.A, QueryType.AAAA })
            {
                var address = await dns.QueryAsync(domain, type, cancellationToken: ct);
                if (address.HasError)
                    return EmailProblemKind.DomainLookupFailed;
                if (address.Answers.OfType<AddressRecord>().Any())
                    return null;
            }
            return EmailProblemKind.DomainHasNoMailServer;
        }
        catch (DnsResponseException ex)
        {
            logger.LogWarning(ex, "DNS lookup failed for mail domain {Domain}", domain);
            return EmailProblemKind.DomainLookupFailed;
        }
        catch (ArgumentException ex)
        {
            // Not a valid DNS name, so no such domain can exist.
            logger.LogInformation(ex, "Mail domain {Domain} is not a valid DNS name", domain);
            return EmailProblemKind.DomainNotFound;
        }
    }

    public async Task<IReadOnlyList<(Guid UserId, string Email)>> BackfillLegacyIdentityEmailsAsync(
        Guid actorUserId, CancellationToken ct = default)
    {
        var allInfos = await userService.GetAllUserInfosAsync(ct).ConfigureAwait(false);
        var backfilled = new List<(Guid, string)>();

        foreach (var (info, legacy) in GetUnmatchedLegacyEmails(allInfos))
        {
            // Plain verified row; the next OAuth sign-in attaches the provider tag.
            // A refused row stays unmatched, so the status list keeps showing it; the add logs the reason.
            var emailAddition = await userEmailService.AddVerifiedEmailAsync(info.Id, legacy, ct);
            if (emailAddition.ErrorKey is not null)
                continue;
            if (!emailAddition.Added)
            {
                // The user already has an unverified row for the address. Verify it instead; an address
                // another account has confirmed is refused, and the row stays listed until the two are merged.
                var verification = await userEmailService.AdminMarkVerifiedAsync(
                    info.Id, emailAddition.EmailId, actorUserId, ct);
                if (verification.NoPendingVerification || verification.ErrorKey is not null)
                    continue;
            }
            await audit.LogAsync(
                UsersAuditActions.LegacyIdentityEmailBackfilled, AuditSubjectTypes.User, info.Id,
                $"Backfilled verified UserEmail row from legacy User.Email column: {legacy}",
                actorUserId);
            backfilled.Add((info.Id, legacy));
        }

        return backfilled;
    }

    private static IEnumerable<(UserInfo User, string Email)> GetUnmatchedLegacyEmails(IEnumerable<UserInfo> users)
    {
        foreach (var info in users)
        {
            // Never present or copy a tombstone's sentinel address as a real email.
            if (info.IsTombstone) continue;
            var legacy = info.IdentityEmailColumn;
            if (string.IsNullOrEmpty(legacy)) continue;
            // Same match as the add, so a row the add treats as existing never stays listed.
            if (info.UserEmails.Any(e => e.IsVerified && EmailNormalization.EmailsMatch(e.Email, legacy))) continue;
            yield return (info, legacy);
        }
    }
}
