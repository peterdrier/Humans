using Humans.MailingList.Contracts;

namespace Humans.MailerLite.Services;

/// <summary>A MailingList audience mirrored into one MailerLite group.</summary>
internal sealed class MailerLiteGroupAudience(IMailingListService mailingList, string key, string groupName)
    : IMailerLiteAudience
{
    /// <summary>
    /// Which MailingList audience each group mirrors, in push order. Group names are what MailerLite holds:
    /// renaming one strands the old group there.
    /// </summary>
    public static readonly IReadOnlyList<(string AudienceKey, string GroupName)> Groups =
    [
        ("ticket-no-shifts", "Humans - Ticket no Shifts"),
        ("has-shift", "Humans - Has Shift"),
        ("has-shift-setup", "Humans - Has Shift - Setup"),
        ("has-shift-event", "Humans - Has Shift - Event"),
        ("has-shift-strike", "Humans - Has Shift - Strike"),
        ("has-ticket", "Humans - Has Ticket"),
        ("marketing", "Humans - Marketing"),
        ("marketing-no-ticket", "Humans - Marketing no Ticket"),
    ];

    public string Key => key;

    public string DisplayName { get; } = mailingList.GetAudiences().Single(a => string.Equals(a.Key, key, StringComparison.Ordinal)).DisplayName;

    public string MailerLiteGroupName => groupName;

    public Task<IReadOnlySet<Guid>> ComputeMemberUserIdsAsync(CancellationToken ct) =>
        mailingList.GetMemberUserIdsAsync(key, ct);
}
