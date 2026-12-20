using Humans.Audit.Contracts;

namespace Humans.Governance;

/// <summary>The audit actions Governance writes. Names are stored on audit rows: never rename one.</summary>
internal sealed class GovernanceAuditActions : AuditActionContributor
{
    public static readonly AuditActionDefinition TierApplicationApproved = new("TierApplicationApproved", AuditKept.Forever, Verb: "approved tier application for");

    public static readonly AuditActionDefinition TierApplicationRejected = new("TierApplicationRejected", AuditKept.Forever, Verb: "rejected tier application for");

    public static readonly AuditActionDefinition TierApplicationWithdrawn = new("TierApplicationWithdrawn", AuditKept.Forever);

    public static readonly AuditActionDefinition TierDowngraded = new("TierDowngraded", AuditKept.Forever);

    // Kept so past entries stay readable; nothing writes it now.
    public static readonly AuditActionDefinition TierTermExpiryCorrected = new("TierTermExpiryCorrected", AuditKept.Forever);

    public static readonly AuditActionDefinition GovernanceBodyLinksCopied = new("GovernanceBodyLinksCopied", AuditKept.Forever);

    public static readonly AuditActionDefinition GovernanceBodyLinksChanged = new("GovernanceBodyLinksChanged", AuditKept.Forever);

    public static readonly AuditActionDefinition BoardPositionSet = new("BoardPositionSet", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteOpened = new("AssemblyVoteOpened", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteStopped = new("AssemblyVoteStopped", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteExtended = new("AssemblyVoteExtended", AuditKept.Forever);

    // From the temporary seat change on the General Assembly admin page.
    public static readonly AuditActionDefinition AssemblyVoteSeatsChanged = new("AssemblyVoteSeatsChanged", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteCancelled = new("AssemblyVoteCancelled", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteClosed = new("AssemblyVoteClosed", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVotePeeked = new("AssemblyVotePeeked", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyBallotCast = new("AssemblyBallotCast", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyBallotChanged = new("AssemblyBallotChanged", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyBallotsShredded = new("AssemblyBallotsShredded", AuditKept.Forever);

    /// <summary>No longer written: no screen lists ballots. Kept so old rows still read.</summary>
    public static readonly AuditActionDefinition AssemblyBallotsViewed = new("AssemblyBallotsViewed", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteRosterMerged = new("AssemblyVoteRosterMerged", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteRemindersSent = new("AssemblyVoteRemindersSent", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteDrafted = new("AssemblyVoteDrafted", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteDraftEdited = new("AssemblyVoteDraftEdited", AuditKept.Forever);

    public static readonly AuditActionDefinition AssemblyVoteDraftDeleted = new("AssemblyVoteDraftDeleted", AuditKept.Forever);

    public static readonly AuditActionDefinition GeneralAssemblyCreated = new("GeneralAssemblyCreated", AuditKept.Forever);

    public static readonly AuditActionDefinition GeneralAssemblyEdited = new("GeneralAssemblyEdited", AuditKept.Forever);

    public static readonly AuditActionDefinition GeneralAssemblyDeleted = new("GeneralAssemblyDeleted", AuditKept.Forever);

    public static readonly AuditActionDefinition GeneralAssemblyAnnounced = new("GeneralAssemblyAnnounced", AuditKept.Forever);

    public static readonly AuditActionDefinition GeneralAssemblyVotingOpened = new("GeneralAssemblyVotingOpened", AuditKept.Forever);
}
