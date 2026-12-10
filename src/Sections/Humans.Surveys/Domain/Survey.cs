using Humans.Surveys.Contracts;
using NodaTime;

namespace Humans.Surveys.Domain;

internal sealed class Survey
{
    public Guid Id { get; init; }
    public LocalizedText Title { get; set; } = LocalizedText.Empty;
    public LocalizedText Intro { get; set; } = LocalizedText.Empty;
    public LocalizedText ThankYou { get; set; } = LocalizedText.Empty;
    public LocalizedText InvitationEmailSubject { get; set; } = LocalizedText.Empty;
    public LocalizedText InvitationEmailMessage { get; set; } = LocalizedText.Empty;
    public string DefaultCulture { get; set; } = "en";
    public bool AllowAnonymous { get; set; }
    public bool? IsAsociadoVote { get; set; }
    public SurveyStatus Status { get; set; } = SurveyStatus.Draft;
    public Instant? OpensAt { get; set; }
    public Instant? ClosesAt { get; set; }
    public SurveyAudienceType? AudienceType { get; set; }
    public Guid? AudienceTeamId { get; set; }                 // bare Guid when AudienceType == Team
    public Instant? AudienceLoggedInSince { get; set; }       // cutoff when AudienceType == LoggedInSince; users with LastSignInAt >= cutoff match
    public string? PublicSlug { get; set; }                   // shareable answering link; identified surveys require sign-in; null = invite-only
    public int PublicStartedCount { get; set; }               // all slug-path starts; tracked users also have a per-person ledger row
    public Guid CreatedByUserId { get; init; }
    public string? OwnerKind { get; set; }                    // "Workgroup" when made for a work group; null = the maker's own
    public Guid? OwnerId { get; set; }                        // bare Guid of that owner; set and cleared together with OwnerKind
    public bool? ShareResults { get; set; }                   // true: totals shown to everyone once closed; null/false: not shared. Set only while Draft
    public Instant? SubmittedAt { get; set; }                  // stamped entering PendingApproval; cleared on approve/reject
    public string? RejectionNote { get; set; }                 // reviewer's note when a submission is rejected back to Draft; cleared on resubmit/approve
    public Instant CreatedAt { get; init; }
    public Instant UpdatedAt { get; set; }
    public ICollection<SurveyQuestion> Questions { get; set; } = new List<SurveyQuestion>();
}
