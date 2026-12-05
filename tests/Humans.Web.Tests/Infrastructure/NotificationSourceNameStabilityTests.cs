using AwesomeAssertions;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Web.Tests.Infrastructure;

/// <summary>
/// A source's name is stored on every notification row, so renaming a declared name strands the rows that carry
/// the old one. Every name below has been stored; a section that drops one needs a data migration first.
/// </summary>
public sealed class NotificationSourceNameStabilityTests
{
    private static readonly string[] StoredNames =
    [
        "TeamMemberAdded", "ShiftCoverageGap", "ShiftSignupChange", "ConsentReviewNeeded", "ApplicationSubmitted",
        "SyncError", "TermRenewalReminder", "ApplicationApproved", "ApplicationRejected", "VolunteerApproved", "ProfileRejected",
        "AccessSuspended", "ReConsentRequired", "TeamJoinRequestSubmitted", "TeamJoinRequestDecided",
        "FeedbackResponse", "WorkspaceCredentialsReady", "RoleAssignmentChanged", "CampaignReceived",
        "TeamMemberRemoved", "ShiftAssigned", "GoogleDriftDetected", "FacilitatedMessageReceived",
        "LegalDocumentPublished", "CampMembershipApproved", "CampMembershipRejected", "CampMembershipSeasonClosed",
        "CampRoleAssigned", "IssueComment", "IssueStatusChanged", "IssueAssigned", "IssueSubmitted",
        "RideshareInterestReceived", "RideshareInterestAccepted", "RideshareInterestDeclined", "AssemblyVoteOpened",
        "WorkgroupRegistrationPending", "WorkgroupRegistrationDecided", "WorkgroupReportingDue",
        "WorkgroupDocumentActivity", "WorkgroupDispositionRecorded", "WorkgroupMembershipRequested",
        "WorkgroupMembershipDecided", "PreapprovalFileBy", "PreapprovalApplicationReceived",
        "PreapprovalGrantDecided", "GrantReceived", "GrantRevoked", "ShiftSignupReviewed",
    ];

    [HumansFact]
    public async Task StoredSourceNames_Each_IsStillDeclared()
    {
        await using var factory = new NoDatabaseFactory();

        var declared = factory.Services.GetServices<INotificationSourceContributor>()
            .SelectMany(c => c.Sources)
            .Select(s => s.Name)
            .ToList();

        declared.Should().Contain(StoredNames);
    }
}
