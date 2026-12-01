using Humans.Governance.Contracts;
using Humans.Consent.Contracts;
using Humans.Users.Contracts;

namespace Humans.Consent.Services;

internal sealed record ReviewQueueData(
    List<UserInfo> Pending,
    List<UserInfo> Flagged,
    Dictionary<Guid, ConsentProgress> ConsentProgress,
    IReadOnlyDictionary<Guid, MembershipTier> Tiers);
