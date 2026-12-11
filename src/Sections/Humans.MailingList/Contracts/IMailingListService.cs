using Humans.Base.Interfaces;

namespace Humans.MailingList.Contracts;

/// <summary>
/// The vendor-neutral audiences a mailing-list provider mirrors. Every audience already excludes Marketing opt-outs
/// and humans waiting out their deletion grace period.
/// </summary>
public interface IMailingListService : IApplicationService
{
    IReadOnlyList<MailingListAudience> GetAudiences();

    /// <summary>Throws <see cref="KeyNotFoundException"/> for a key <see cref="GetAudiences"/> doesn't list.</summary>
    Task<IReadOnlySet<Guid>> GetMemberUserIdsAsync(string audienceKey, CancellationToken ct = default);
}

/// <summary>One audience. Its <c>Key</c> is stable and URL-safe: providers key their sync state by it.</summary>
public sealed record MailingListAudience(string Key, string DisplayName);
