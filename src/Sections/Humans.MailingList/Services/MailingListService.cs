using Humans.MailingList.Contracts;
using Humans.MailingList.Services.Audiences;

namespace Humans.MailingList.Services;

internal sealed class MailingListService(IEnumerable<AudienceBase> audiences) : IMailingListService
{
    private readonly IReadOnlyList<AudienceBase> _audiences = audiences.ToList();

    public IReadOnlyList<MailingListAudience> GetAudiences() =>
        _audiences.Select(a => new MailingListAudience(a.Key, a.DisplayName)).ToList();

    public Task<IReadOnlySet<Guid>> GetMemberUserIdsAsync(string audienceKey, CancellationToken ct = default)
    {
        var audience = _audiences.FirstOrDefault(a => string.Equals(a.Key, audienceKey, StringComparison.Ordinal))
            ?? throw new KeyNotFoundException($"No mailing-list audience '{audienceKey}'.");
        return audience.ComputeMemberUserIdsAsync(ct);
    }
}
