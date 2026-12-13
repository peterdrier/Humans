using Humans.Governance.Domain;
using NodaTime;
using Humans.Auth.Contracts;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Governance.Services;

internal sealed class GovernanceNotificationMeters(
    IGovernanceManagement applications,
    IStringLocalizer<GovernanceResource> localizer,
    ISystemRoleService roles,
    IAssemblyVoteService votes,
    IClock clock) : INotificationMeterContributor
{
    public async Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(
        Guid viewerId, CancellationToken ct = default)
    {
        var work = new List<NotificationMeter>();
        var ballots = await votes.GetOutstandingVotesAsync(viewerId, ct);
        if (ballots.Count > 0)
        {
            work.Add(new NotificationMeter
            {
                Title = localizer["Governance_Meter_Ballots"],
                Count = ballots.Count,
                Audience = localizer["Governance_Meter_Voter"],
                ActionUrl = ballots.Count == 1 ? $"/Governance/Votes/{ballots[0]}" : "/Governance/Votes",
                Priority = 11,
                PromptKeys = ballots.Select(id => (GovernanceNotificationSources.AssemblyVoteOpened.Name,
                    GovernanceNotificationSources.Key(id))).ToList(),
            });
        }

        var today = clock.GetCurrentInstant().InUtc().Date;
        var history = await applications.GetUserApplicationsAsync(viewerId, ct);
        foreach (var tier in history.GroupBy(a => a.MembershipTier))
        {
            var term = tier.Where(a => a.Status == ApplicationStatus.Approved).MaxBy(a => a.TermExpiresAt);
            if (term?.TermExpiresAt is not { } end || end < today || end > TermExpiryCalculator.GetRenewalThreshold(today)
                || tier.Any(a => a.Status == ApplicationStatus.Submitted)) continue;

            work.Add(new NotificationMeter
            {
                Title = localizer["Governance_Meter_Renewal", term.MembershipTier],
                Count = 1,
                Audience = localizer["Governance_Meter_TermHolder"],
                ActionUrl = "/Governance/Applications",
                Priority = 8,
                PromptKeys = [(GovernanceNotificationSources.TermRenewalReminder.Name, GovernanceNotificationSources.Key(term.Id))],
            });
        }

        if (!await roles.IsUserBoardMemberAsync(viewerId, ct)) return work;
        var count = await applications.GetUnvotedApplicationCountAsync(viewerId, ct);
        if (count > 0)
        {
            work.Add(new NotificationMeter
            {
                Title = localizer["Governance_Meter_ApplicationsPendingVote"],
                Count = count,
                ActionUrl = "/Governance/BoardVoting",
                Audience = localizer["Governance_Meter_AudienceBoard"],
                Priority = 9,
            });
        }
        return work;
    }
}
