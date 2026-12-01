using Humans.Governance.Contracts;
using System.Globalization;
using System.Net;
using Humans.Base.Configuration;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Humans.Governance.Domain;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using NodaTime;

namespace Humans.Governance.Services;

/// <summary>
/// One method per template, rendered in the recipient's culture. Pure — no I/O, no persistence.
/// </summary>
internal sealed class GovernanceEmails(
    IOptions<EmailSettings> settings,
    IStringLocalizer<GovernanceResource> localizer,
    ILogger<GovernanceEmails> logger)
{
    private readonly EmailSettings _settings = settings.Value;

    public EmailMessage ApplicationApproved(Guid userId, string userEmail, string userName, MembershipTier tier, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            userEmail, userName, userId,
            L("Governance_Email_ApplicationApproved_Subject"),
            localizer["Governance_Email_ApplicationApproved_Body", Encode(userName), tier, _settings.BaseUrl],
            "application_approved", MessageCategory.Governance));

    public EmailMessage ApplicationRejected(Guid userId, string userEmail, string userName, MembershipTier tier, string reason, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            userEmail, userName, userId,
            L("Governance_Email_ApplicationRejected_Subject"),
            localizer["Governance_Email_ApplicationRejected_Body", Encode(userName), tier, ReasonLine(reason), _settings.AdminAddress],
            "application_rejected", MessageCategory.Governance));

    public EmailMessage TermRenewalReminder(Guid userId, string userEmail, string userName, string tierName, LocalDate expiresAt, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            userEmail, userName, userId,
            localizer["Governance_Email_TermRenewalReminder_Subject", tierName],
            localizer["Governance_Email_TermRenewalReminder_Body", Encode(userName), Encode(tierName), Encode(expiresAt.ToDate()), _settings.BaseUrl],
            "term_renewal_reminder", MessageCategory.Governance));

    public EmailMessage AssemblyVoteOpened(Guid userId, string toEmail, string userName, string voteTitle, LocalDateTime closesAt, bool isOfficial, string voteUrl, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            toEmail, userName, userId,
            localizer["Governance_Email_AssemblyVoteOpened_Subject", voteTitle],
            localizer["Governance_Email_AssemblyVoteOpened_Body", Encode(userName), Encode(voteTitle),
                Encode(closesAt.ToDateTime()), AbsoluteUrl(voteUrl), IndicativeNote(isOfficial)],
            "assembly_vote_opened", MessageCategory.System));

    public EmailMessage AssemblyVoteReminder(Guid userId, string toEmail, string userName, string voteTitle, LocalDateTime closesAt, bool isOfficial, string voteUrl, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            toEmail, userName, userId,
            localizer["Governance_Email_AssemblyVoteReminder_Subject", voteTitle],
            localizer["Governance_Email_AssemblyVoteReminder_Body", Encode(userName), Encode(voteTitle),
                Encode(closesAt.ToDateTime()), AbsoluteUrl(voteUrl), IndicativeNote(isOfficial)],
            "assembly_vote_reminder", MessageCategory.System));

    public EmailMessage AssemblyVoteCancelled(Guid userId, string toEmail, string userName, string voteTitle, string reason, string? culture = null)
        => Localized(culture, () => new EmailMessage(
            toEmail, userName, userId,
            localizer["Governance_Email_AssemblyVoteCancelled_Subject", voteTitle],
            localizer["Governance_Email_AssemblyVoteCancelled_Body", Encode(userName), Encode(voteTitle), localizer["Governance_Email_ReasonLine", Encode(reason)]],
            "assembly_vote_cancelled", MessageCategory.System));

    /// <summary>
    /// The General Assembly call: when and where, the intro (Markdown), and the numbered agenda with
    /// each item's ballot line.
    /// </summary>
    public EmailMessage GeneralAssemblyAnnounced(
        Guid userId, string toEmail, string userName, LocalDateTime startsAt, string location, string intro,
        IReadOnlyList<(string Title, AssemblyVoteKind Kind, RequiredMajority Majority)> items, string agendaUrl,
        string? culture = null)
        => Localized(culture, () => new EmailMessage(
            toEmail, userName, userId,
            localizer["Governance_Email_GeneralAssembly_Subject", startsAt.Date.ToDate()],
            localizer["Governance_Email_GeneralAssembly_Body", Encode(userName), Encode(startsAt.ToDateTime()),
                PlaceHtml(location), SanitizedMarkdownRenderer.Render(intro), AgendaList(items), AbsoluteUrl(agendaUrl)],
            "general_assembly_announced", MessageCategory.System));

    /// <summary>
    /// Voting on an assembly's agenda is open: the items, each election's candidates, and that the
    /// Board ends it during the assembly. Never a closing date: an agenda item has none to announce.
    /// </summary>
    public EmailMessage GeneralAssemblyVotingOpened(
        Guid userId, string toEmail, string userName, LocalDateTime startsAt,
        IReadOnlyList<(string Title, IReadOnlyList<string> Candidates)> items, bool isOfficial, string agendaUrl,
        string? culture = null)
        => Localized(culture, () => new EmailMessage(
            toEmail, userName, userId,
            localizer["Governance_Email_GeneralAssemblyVotingOpened_Subject", startsAt.Date.ToDate()],
            localizer["Governance_Email_GeneralAssemblyVotingOpened_Body", Encode(userName), OpenItemList(items),
                Encode(startsAt.ToDateTime()), IndicativeNote(isOfficial), AbsoluteUrl(agendaUrl)],
            "general_assembly_voting_opened", MessageCategory.System));

    private string OpenItemList(IReadOnlyList<(string Title, IReadOnlyList<string> Candidates)> items) =>
        "<ul>" + string.Concat(items.Select(i => i.Candidates.Count == 0
            ? $"<li><strong>{Encode(i.Title)}</strong></li>"
            : $"<li><strong>{Encode(i.Title)}</strong><br/>"
              + $"{Encode(localizer["Governance_Email_GeneralAssemblyVotingOpened_Candidates", string.Join(", ", i.Candidates)])}</li>"))
        + "</ul>";

    /// <summary>The meeting link itself when the place is one, so the call is one click away.</summary>
    private static string PlaceHtml(string location) =>
        AssemblyVoteService.SafeInfoUrl(location) is { } url
            ? $"<a href=\"{Encode(url)}\">{Encode(url)}</a>"
            : Encode(location);

    private string AgendaList(IReadOnlyList<(string Title, AssemblyVoteKind Kind, RequiredMajority Majority)> items) =>
        items.Count == 0
            ? ""
            : "<ol>" + string.Concat(items.Select(i =>
                $"<li><strong>{Encode(i.Title)}</strong><br/>{Encode(L(AssemblyVotePresentation.AgendaKindKey(i.Kind, i.Majority)))}</li>"))
              + "</ol>";

    /// <summary>Optional rejection reason — omitted entirely rather than rendered empty.</summary>
    private string ReasonLine(string? reason) =>
        string.IsNullOrEmpty(reason) ? "" : localizer["Governance_Email_ReasonLine", Encode(reason)];

    /// <summary>The "your ballot is not counted" caveat carried only by indicative votes.</summary>
    private string IndicativeNote(bool isOfficial) =>
        isOfficial ? "" : L("Governance_Email_AssemblyVote_IndicativeNote");

    /// <summary>
    /// Webmail has no Humans origin, so a root-relative path in an email resolves against
    /// the reader's own host; callers pass the in-app path and the absolute link is built here.
    /// </summary>
    private string AbsoluteUrl(string path) =>
        $"{_settings.BaseUrl.TrimEnd('/')}/{path.TrimStart('/')}";

    private string L(string key) => localizer[key].Value;

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private EmailMessage Localized(string? culture, Func<EmailMessage> build)
    {
        using (new CultureScope(culture, logger))
        {
            return build() with { Culture = CultureInfo.CurrentUICulture.Name };
        }
    }
}
