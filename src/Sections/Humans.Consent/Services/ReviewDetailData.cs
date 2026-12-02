using Humans.Consent.Contracts;
using NodaTime;

namespace Humans.Consent.Services;

internal sealed record ReviewDetailData(
    ReviewProfileDetail? Profile,
    int ConsentCount,
    int RequiredConsentCount);

internal sealed record ReviewProfileDetail(
    string FirstName,
    string LastName,
    ConsentCheckStatus? ConsentCheckStatus,
    string? ConsentCheckNotes,
    Instant CreatedAt);
