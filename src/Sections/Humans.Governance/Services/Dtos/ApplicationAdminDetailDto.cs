using Humans.Governance.Domain;
using Humans.Governance.Contracts;
using NodaTime;

namespace Humans.Governance.Services.Dtos;

internal sealed record ApplicationAdminDetailDto(
    Guid Id,
    Guid UserId,
    string UserEmail,
    ApplicationStatus Status,
    MembershipTier MembershipTier,
    string Motivation,
    string? AdditionalInfo,
    string? SignificantContribution,
    string? RoleUnderstanding,
    AsociadoCriteria? AsociadoCriteria,
    string? Language,
    Instant SubmittedAt,
    Guid? ReviewedByUserId,
    string? DecisionNote,
    IReadOnlyList<ApplicationStateHistoryDto> History)
{
    /// <summary>Only a Submitted application can be approved or rejected — the status rule
    /// <c>ApproveAsync</c>/<c>RejectAsync</c> enforce (they also refuse it with no votes cast).</summary>
    public bool CanApproveReject => Status == ApplicationStatus.Submitted;
}
