using Humans.Users.Services;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Users.Models.EmailProblems;

internal sealed class EmailProblemsListViewModel
{
    public Instant ScannedAt { get; init; }
    public int TotalProblems =>
        SingleUserIssues.Count + SystemLevelIssues.Count + LegacyEmailRows.Count + MailDomainRows.Count;

    public IReadOnlyList<SingleUserIssueRow> SingleUserIssues { get; init; } = [];
    public IReadOnlyList<SystemLevelIssueRow> SystemLevelIssues { get; init; } = [];
    public IReadOnlyList<LegacyEmailRow> LegacyEmailRows { get; init; } = [];
    public IReadOnlyList<MailDomainRow> MailDomainRows { get; init; } = [];

    public static EmailProblemsListViewModel From(
        EmailProblemsReport report,
        IReadOnlyDictionary<Guid, UserInfo> users)
    {
        string DisplayName(Guid? id) =>
            id is { } g && users.TryGetValue(g, out var u) ? u.BurnerName : "(unknown)";

        var singleUserMap = new Dictionary<Guid, List<string>>();
        var systemLevel = new List<SystemLevelIssueRow>();
        var legacyEmails = new List<LegacyEmailRow>();
        var mailDomains = new List<MailDomainRow>();

        foreach (var p in report.Problems)
        {
            switch (p.Kind)
            {
                case EmailProblemKind.MultipleIsPrimary
                    or EmailProblemKind.ZeroIsPrimary
                    or EmailProblemKind.Unverified
                    when p.UserId is { } u:
                    if (!singleUserMap.TryGetValue(u, out var list))
                    {
                        list = [];
                        singleUserMap[u] = list;
                    }
                    list.Add(p.Kind switch
                    {
                        EmailProblemKind.MultipleIsPrimary => "multiple IsPrimary",
                        EmailProblemKind.ZeroIsPrimary => "zero IsPrimary",
                        EmailProblemKind.Unverified => $"unverified: {p.Email}",
                        _ => p.Kind.ToString()
                    });
                    break;

                case EmailProblemKind.OrphanUserEmail:
                    systemLevel.Add(new SystemLevelIssueRow(
                        p.Kind, p.UserEmailId, p.UserId,
                        $"Orphan UserEmail \"{p.Email}\" (was userId {p.UserId})"));
                    break;

                case EmailProblemKind.GhostExternalLogins:
                    systemLevel.Add(new SystemLevelIssueRow(
                        p.Kind, null, p.UserId,
                        $"Ghost AspNetUserLogins for userId {p.UserId}"));
                    break;

                case EmailProblemKind.LegacyIdentityEmailNotInUserEmails when p.UserId is { } uid:
                    legacyEmails.Add(new LegacyEmailRow(uid, DisplayName(uid), p.Email ?? "(unknown)"));
                    break;

                case EmailProblemKind.DomainNotFound
                    or EmailProblemKind.DomainHasNoMailServer
                    or EmailProblemKind.DomainLookupFailed
                    when p.UserId is { } mailUserId:
                    mailDomains.Add(new MailDomainRow(mailUserId, p.Email ?? "(unknown)", p.Kind switch
                    {
                        EmailProblemKind.DomainNotFound => "Domain does not exist",
                        EmailProblemKind.DomainHasNoMailServer => "Domain has no mail server",
                        _ => "DNS lookup failed",
                    }));
                    break;
            }
        }

        var singleUser = singleUserMap
            .Select(kvp => new SingleUserIssueRow(kvp.Key, DisplayName(kvp.Key), kvp.Value))
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new EmailProblemsListViewModel
        {
            ScannedAt = report.ScannedAt,
            SingleUserIssues = singleUser,
            SystemLevelIssues = systemLevel,
            LegacyEmailRows = legacyEmails
                .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            MailDomainRows = mailDomains
                .OrderBy(r => r.Email[(r.Email.LastIndexOf('@') + 1)..], StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }
}

internal sealed record SingleUserIssueRow(
    Guid UserId, string DisplayName,
    IReadOnlyList<string> ProblemSummaries);

internal sealed record SystemLevelIssueRow(
    EmailProblemKind Kind,
    Guid? UserEmailId,
    Guid? UserId,
    string Detail);

internal sealed record LegacyEmailRow(
    Guid UserId,
    string DisplayName,
    string LegacyEmail);

internal sealed record MailDomainRow(
    Guid UserId,
    string Email,
    string Problem);
