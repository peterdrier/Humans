using Humans.Governance.Contracts;
using Humans.Email.Contracts;
using Humans.Governance.Domain;
using NodaTime;

namespace Humans.Governance.Services;

/// <summary>
/// Built through the same builder the real send path uses, so the gallery cannot drift from
/// what members receive.
/// </summary>
internal sealed class GovernanceEmailPreviews(GovernanceEmails emails) : IEmailPreviewContributor
{
    private static readonly Guid SampleVoteId = new("11111111-1111-1111-1111-111111111111");

    private const string SampleVoteTitle = "Approve the 2026 annual budget";
    private const string SampleReason = "Incomplete profile information";

    private static readonly LocalDateTime SampleClosesAt = new(2026, 4, 1, 18, 0);

    private static readonly LocalDateTime SampleAssemblyStartsAt = new(2026, 12, 16, 18, 0);

    public IReadOnlyList<EmailPreviewSample> Samples(EmailPreviewPersona persona)
    {
        var (culture, name, email) = (persona.Culture, persona.Name, persona.Email);
        var voteUrl = $"/Governance/Votes/{SampleVoteId}";

        return
        [
            new EmailPreviewSample("application-approved", "Application Approved",
                emails.ApplicationApproved(Guid.Empty, email, name, MembershipTier.Colaborador, culture)),
            new EmailPreviewSample("application-rejected", "Application Rejected",
                emails.ApplicationRejected(Guid.Empty, email, name, MembershipTier.Asociado, SampleReason, culture)),
            new EmailPreviewSample("term-renewal-reminder", "Term Renewal Reminder",
                emails.TermRenewalReminder(Guid.Empty, email, name, "Colaborador", SampleClosesAt.Date, culture)),

            // Official on the opened sample, indicative on the reminder, so the gallery shows
            // the "not counted" caveat in both of its states rather than only the empty one.
            new EmailPreviewSample("assembly-vote-opened", "Assembly Vote Opened",
                emails.AssemblyVoteOpened(Guid.Empty, email, name, SampleVoteTitle, SampleClosesAt, isOfficial: true, voteUrl, culture)),
            new EmailPreviewSample("assembly-vote-reminder", "Assembly Vote Reminder (indicative)",
                emails.AssemblyVoteReminder(Guid.Empty, email, name, SampleVoteTitle, SampleClosesAt, isOfficial: false, voteUrl, culture)),
            new EmailPreviewSample("assembly-vote-cancelled", "Assembly Vote Cancelled",
                emails.AssemblyVoteCancelled(Guid.Empty, email, name, SampleVoteTitle, "The motion was withdrawn by the Board", culture)),
            new EmailPreviewSample("general-assembly-announced", "General Assembly Announced",
                emails.GeneralAssemblyAnnounced(Guid.Empty, email, name, SampleAssemblyStartsAt, "Espacio Nobodies, Madrid",
                    "First call at **18:00**, second call at **18:30**. Join online through the link sent to Asociados.",
                    [
                        ("Election of the Secretary and two Vocales", AssemblyVoteKind.RankedChoice, RequiredMajority.Simple),
                        (SampleVoteTitle, AssemblyVoteKind.YesNo, RequiredMajority.Simple),
                        ("Amend Article 12 of the statutes", AssemblyVoteKind.YesNo, RequiredMajority.TwoThirds),
                    ],
                    $"/Governance/Assembly/{SampleVoteId}", culture)),
            new EmailPreviewSample("general-assembly-voting-opened", "General Assembly Voting Opened",
                emails.GeneralAssemblyVotingOpened(Guid.Empty, email, name, SampleAssemblyStartsAt,
                    [
                        ("Election of the Secretary and two Vocales", ["Ana García", "Ben Ortiz", "Carla Ruiz"]),
                        (SampleVoteTitle, []),
                    ],
                    isOfficial: true, $"/Governance/Assembly/{SampleVoteId}", culture)),
            new EmailPreviewSample("general-assembly-vote-reminder", "General Assembly Vote Reminder",
                emails.GeneralAssemblyVoteReminder(Guid.Empty, email, name, SampleAssemblyStartsAt,
                    ["Election of the Secretary and two Vocales", SampleVoteTitle],
                    isOfficial: true, $"/Governance/Assembly/{SampleVoteId}/Vote", culture)),
        ];
    }
}
