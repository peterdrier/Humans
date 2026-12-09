using Humans.Email.Contracts;
using Humans.Shifts.Contracts;
using Humans.Users.Contracts;

namespace Humans.MailerLite.Services.Audiences;

/// <summary>Reads the cached shift view; Setup is the Build period.</summary>
internal sealed class HasShiftAudience(
    IShiftView shiftView,
    IUserService users,
    ICommunicationPreferenceService prefs,
    ShiftPeriod? period = null) : MailerLiteAudienceBase(users, prefs)
{
    private readonly (string Key, string DisplayName, string GroupName) _labels = period switch
    {
        null => ("has-shift", "Volunteers with a shift signup", "Humans - Has Shift"),
        ShiftPeriod.Build => ("has-shift-setup", "Volunteers with a setup shift", "Humans - Has Shift - Setup"),
        ShiftPeriod.Event => ("has-shift-event", "Volunteers with an event shift", "Humans - Has Shift - Event"),
        ShiftPeriod.Strike => ("has-shift-strike", "Volunteers with a strike shift", "Humans - Has Shift - Strike"),
        _ => throw new ArgumentOutOfRangeException(nameof(period), period, null)
    };

    public override string Key => _labels.Key;
    public override string DisplayName => _labels.DisplayName;
    public override string MailerLiteGroupName => _labels.GroupName;

    protected override async Task<IReadOnlySet<Guid>> ComputeRawMemberUserIdsAsync(CancellationToken ct)
    {
        var allUsers = await Users.GetAllUserInfosAsync(ct);
        var ids = allUsers.Select(u => u.Id).ToList();
        var views = await shiftView.GetUsersAsync(ids, ct);
        return views
            .Where(kv => period is { } selected ? kv.Value.HasShiftInPeriod(selected) : kv.Value.HasShift)
            .Select(kv => kv.Key)
            .ToHashSet();
    }
}
