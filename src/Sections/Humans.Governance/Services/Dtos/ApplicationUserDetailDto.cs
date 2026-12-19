using Humans.Governance.Domain;
using Humans.Governance.Contracts;
using NodaTime;

namespace Humans.Governance.Services.Dtos;

internal sealed record ApplicationUserDetailDto(
    Guid Id,
    ApplicationStatus Status,
    MembershipTier MembershipTier,
    string Motivation,
    string? AdditionalInfo,
    string? SignificantContribution,
    string? RoleUnderstanding,
    AsociadoCriteria? AsociadoCriteria,
    Instant SubmittedAt,
    Instant? ResolvedAt,
    Guid? ReviewedByUserId,
    string? DecisionNote,
    IReadOnlyList<ApplicationStateHistoryDto> History)
{
    /// <summary>Only a Submitted application can be withdrawn — the rule <c>WithdrawAsync</c> enforces.</summary>
    public bool CanWithdraw => Status == ApplicationStatus.Submitted;
}
