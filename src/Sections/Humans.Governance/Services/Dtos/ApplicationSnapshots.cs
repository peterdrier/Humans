using Humans.Governance.Domain;
using NodaTime;

using Humans.Governance.Contracts;

namespace Humans.Governance.Services.Dtos;

internal sealed record UserApplicationSnapshot(
    Guid Id,
    ApplicationStatus Status,
    MembershipTier MembershipTier,
    Instant SubmittedAt,
    Instant? ResolvedAt,
    LocalDate? TermExpiresAt);
