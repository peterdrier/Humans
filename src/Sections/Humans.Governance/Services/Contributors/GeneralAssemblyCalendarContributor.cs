using Humans.Calendar.Contracts;
using Humans.Governance.Services.Dtos;
using Microsoft.Extensions.Localization;
using NodaTime;

namespace Humans.Governance.Services.Contributors;

/// <summary>
/// Announced General Assemblies, on every member's personal feed and on the community calendar. Before the
/// announcement the agenda is the Board's draft, so the meeting is not on any calendar either.
/// </summary>
internal sealed class GeneralAssemblyCalendarContributor(
    IAssemblyVoteService votes, IStringLocalizer<GovernanceResource> localizer) : ICalendarFeedContributor
{
    private const string SourceName = "Governance";

    // No end time is stored; two hours blocks the meeting in members' calendars without a schema change.
    private static readonly Duration AssumedLength = Duration.FromHours(2);

    public async Task<IReadOnlyList<CalendarFeedItem>> GetCalendarItemsForUserAsync(
        Guid userId, CancellationToken ct) =>
        [.. (await AnnouncedAsync(ct)).Select(ToItem)];

    public async Task<IReadOnlyList<CalendarFeedItem>> GetPublicItemsForWindowAsync(
        Instant from, Instant to, CancellationToken ct) =>
    [
        .. (await AnnouncedAsync(ct))
        .Where(a => a.StartsAt < to && a.StartsAt + AssumedLength > from)
        .Select(ToItem)
    ];

    private async Task<IEnumerable<GeneralAssemblyListItem>> AnnouncedAsync(CancellationToken ct) => (await votes.GetAssembliesAsync(ct)).Where(a => a.AnnouncedAt is not null);

    private CalendarFeedItem ToItem(GeneralAssemblyListItem a) =>
        new(
            $"general-assembly-{a.Id}@humans.nobodies.team",
            SourceName,
            localizer["Governance_Assembly_Title"].Value,
            string.IsNullOrWhiteSpace(a.Intro) ? null : a.Intro,
            a.StartsAt,
            a.StartsAt + AssumedLength,
            a.MeetingUrl is null ? a.Location : null,
            $"/Governance/Assembly/{a.Id}",
            LocationUrl: a.MeetingUrl);
}
