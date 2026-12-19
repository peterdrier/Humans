using Humans.Governance.Domain;
using Humans.Governance.Contracts;
using NodaTime;

namespace Humans.Governance.Services.Dtos;

internal sealed record BoardVotingDetailData(
    Guid ApplicationId,
    Guid UserId,
    string FirstName,
    string LastName,
    MembershipTier MembershipTier,
    string Motivation,
    string? AdditionalInfo,
    string? SignificantContribution,
    string? RoleUnderstanding,
    AsociadoCriteria? AsociadoCriteria,
    Instant SubmittedAt,
    IReadOnlyList<BoardVoteRow> Votes);
