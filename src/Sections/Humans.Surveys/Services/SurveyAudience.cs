using Humans.Base.Extensions;
using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Surveys.Contracts;
using Humans.Surveys.Services.WordingCheck;
using Humans.Governance.Contracts;
using Humans.Shifts.Contracts;
using Humans.Surveys.Domain;
using Humans.Teams.Contracts;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Surveys.Services;

internal sealed class SurveyAudience(
    ITeamService teamService,
    IUserService userService,
    IGovernanceService governanceService,
    ITicketService ticketService,
    IShiftView shiftView,
    ISystemRoleService roles,
    ILogger<SurveyAudience> logger) : IApplicationService
{
    /// <summary>
    /// The audience facts the wording check sends to the model. Readers are the people who read every survey's named
    /// answers (Surveys Admin, Admin, Board). A coordinator coordinates their own team's members and, for a
    /// department, its sub-teams' members; system teams are left out because they coordinate nobody.
    /// </summary>
    internal async Task<SurveyAudienceFacts> DescribeAsync(SurveyEditInput survey, Guid authorId, CancellationToken ct)
    {
        IReadOnlySet<Guid> recipients = survey.AudienceType is { } type
            ? await ResolveRecipientIdsAsync(type, survey.AudienceTeamId, survey.AudienceLoggedInSince, ct)
            : new HashSet<Guid>();
        var hasPublicLink = !string.IsNullOrWhiteSpace(survey.PublicSlug);

        var readers = new HashSet<Guid>();
        foreach (var role in new[] { RoleNames.Admin, RoleNames.Board, SurveysRoles.SurveysAdmin })
            readers.UnionWith(await roles.GetActiveUserIdsInRoleAsync(role, ct));

        var teams = (await teamService.GetTeamsAsync(ct)).Values
            .Where(team => team.IsActive && !team.IsSystemTeam)
            .ToList();
        var byId = teams.ToDictionary(team => team.Id);
        var teamsWithRecipients = teams
            .Where(team => team.Members.Any(member => recipients.Contains(member.UserId)))
            .ToList();

        // Recipients each person coordinates: members of a team they coordinate, or of a sub-team of it.
        var coordinated = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var team in teamsWithRecipients)
        {
            var coordinators = Coordinators(team);
            if (team.ParentTeamId is { } parentId && byId.TryGetValue(parentId, out var parent))
                coordinators.UnionWith(Coordinators(parent));
            foreach (var coordinator in coordinators)
            {
                if (!coordinated.TryGetValue(coordinator, out var set))
                    coordinated[coordinator] = set = [];
                set.UnionWith(team.Members.Select(member => member.UserId).Where(recipients.Contains));
            }
        }

        var readersWhoCoordinate = readers.Where(coordinated.ContainsKey).ToList();
        var users = await userService.GetAllUserInfosAsync(ct);
        var languages = users
            .Where(user => recipients.Contains(user.Id))
            .GroupBy(user => user.PreferredLanguage, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

        return new SurveyAudienceFacts(
            Audience: DescribeAudience(survey, teamsWithRecipients.Count),
            RecipientCount: survey.AudienceType is null ? null : recipients.Count,
            HasPublicLink: hasPublicLink,
            RecipientTeamCount: survey.AudienceType is null ? null : teamsWithRecipients.Count,
            Anonymity: DescribeAnonymity(survey, hasPublicLink),
            NamedAnswerReaders: readers.Count,
            // A work group's survey belongs to the group: its coordinators read the results, not the maker.
            AuthorReadsAfterClose: survey.MadeForId is null && !readers.Contains(authorId),
            WorkGroupCoordinatorsReadAfterClose: survey.MadeForId is not null,
            RecipientsCoordinatedByAuthor: survey.AudienceType is null ? null : coordinated.GetValueOrDefault(authorId)?.Count ?? 0,
            ReadersWhoCoordinateRecipients: readersWhoCoordinate.Count,
            RecipientsCoordinatedByReaders: survey.AudienceType is null
                ? null
                : readersWhoCoordinate.SelectMany(reader => coordinated[reader]).Distinct().Count(),
            RecipientLanguages: languages);

        static HashSet<Guid> Coordinators(TeamInfo team) => team.Members
            .Where(member => member.Role == TeamMemberRole.Coordinator)
            .Select(member => member.UserId)
            .ToHashSet();
    }

    private static string DescribeAudience(SurveyEditInput survey, int teamCount) => survey.AudienceType switch
    {
        null => "No invited audience: only people who open the public link.",
        SurveyAudienceType.Team => "The direct members of one team.",
        SurveyAudienceType.AllActiveMembers => $"Every active member of the whole organisation, across {teamCount} teams.",
        SurveyAudienceType.Asociados => $"Every Asociado (voting member) of the association, across {teamCount} teams.",
        SurveyAudienceType.TicketHolders => $"Everyone holding a ticket for the current event, across {teamCount} teams.",
        SurveyAudienceType.ShiftParticipants => $"Every member with a volunteer shift, across {teamCount} teams.",
        SurveyAudienceType.LoggedInSince => $"Everyone who has signed in since a given date, across {teamCount} teams.",
        _ => "Unknown.",
    };

    private static string DescribeAnonymity(SurveyEditInput survey, bool hasPublicLink)
    {
        if (survey.IsAsociadoVote)
            return "A vote: who took part is recorded, but answers are never linked to the person.";
        var invited = survey.AllowAnonymous
            ? "Each respondent chooses: named, counted only (participation recorded, answers not linked to them) or anonymous. Named is preselected."
            : "Every answer is named.";
        return hasPublicLink
            ? invited + " Answers through the public link from someone not signed in are always anonymous."
            : invited;
    }

    /// <summary>
    /// Resolves an audience predicate into the set of recipient user ids via cross-section read
    /// interfaces. No marketing opt-out filter — surveys are System/always-send.
    /// </summary>
    internal async Task<IReadOnlySet<Guid>> ResolveRecipientIdsAsync(
        SurveyAudienceType type, Guid? teamId, Instant? loggedInSince, CancellationToken ct)
    {
        switch (type)
        {
            case SurveyAudienceType.Team:
                {
                    if (teamId is null) return new HashSet<Guid>();
                    var team = await teamService.GetTeamAsync(teamId.Value, ct);
                    return team?.Members.Select(m => m.UserId).ToHashSet() ?? new HashSet<Guid>();
                }

            case SurveyAudienceType.AllActiveMembers:
                return (await ActiveMemberIdsAsync(ct)).ToHashSet();

            case SurveyAudienceType.Asociados:
                {
                    var tiers = await governanceService.GetMembershipTiersAsync(ct);
                    return (await userService.GetAllUserInfosAsync(ct))
                        .Where(user => IsEligibleAsociado(user)
                            && tiers.GetValueOrDefault(user.Id) == MembershipTier.Asociado)
                        .Select(user => user.Id)
                        .ToHashSet();
                }

            case SurveyAudienceType.TicketHolders:
                {
                    var orders = await ticketService.GetTicketOrdersAsync(ct);
                    return orders
                        .Where(o => o.IsCurrentEvent)
                        .SelectMany(o => o.Attendees)
                        .Where(a => a.MatchedUserId.HasValue
                            && (a.Status == TicketAttendeeStatus.Valid || a.Status == TicketAttendeeStatus.CheckedIn))
                        .Select(a => a.MatchedUserId!.Value)
                        .ToHashSet();
                }

            case SurveyAudienceType.ShiftParticipants:
                {
                    var activeIds = await ActiveMemberIdsAsync(ct);
                    var views = await shiftView.GetUsersAsync(activeIds, ct);
                    return views
                        .Where(kv => kv.Value.HasShift)
                        .Select(kv => kv.Key)
                        .ToHashSet();
                }

            case SurveyAudienceType.LoggedInSince:
                {
                    // Null LastSignInAt never matches (predates tracking). Deliberately no IsApproved filter:
                    // mid-onboarding users belong in this audience. Deletion-pending, rejected and suspended
                    // accounts can't reach the survey, so they are never invited.
                    if (loggedInSince is null) return new HashSet<Guid>();
                    var users = await userService.GetAllUserInfosAsync(ct);
                    return users
                        .Where(u => u.LastSignInAt is { } lastSignIn && lastSignIn >= loggedInSince.Value)
                        .Where(u => !u.IsDeletionPending)
                        .Where(u => u.State is not (UserState.Rejected or UserState.Suspended or UserState.AdminSuspended))
                        .Select(u => u.Id)
                        .ToHashSet();
                }

            default:
                // Unknown audience type resolves to nobody, silently — the send would look like
                // it worked while inviting no one.
                logger.SwitchDefaultWarn(type);
                return new HashSet<Guid>();
        }
    }

    private async Task<List<Guid>> ActiveMemberIdsAsync(CancellationToken ct)
    {
        var users = await userService.GetAllUserInfosAsync(ct);
        return users
            .Where(u => u.State == UserState.Active && !u.IsFake && !u.IsDeletionPending)
            .Select(u => u.Id)
            .ToList();
    }

    /// <summary>The account half of Asociado eligibility; the tier half is Governance's
    /// (<see cref="IGovernanceService.GetMembershipTierAsync"/>). The Consent Admin's review
    /// does not gate voting.</summary>
    private static bool IsEligibleAsociado(UserInfo? user)
        => user is
        {
            IsGdprAnonymized: false,
            IsDeletionPending: false,
            IsMerged: false,
            State: UserState.Active,
        };

    internal async Task<bool> IsEligibleAsociadoAsync(Guid userId, CancellationToken ct = default)
    {
        // Every caller passes an id a draft, invitation or response is stored under. A merged-away
        // id resolves to an eligible survivor, but answering under the archived id would let one
        // Asociado hold two ballots, so eligibility requires the stored id to be the live one.
        var info = await userService.GetUserInfoAsync(userId, ct);
        return info is not null && info.Id == userId
            && IsEligibleAsociado(info)
            && await governanceService.GetMembershipTierAsync(userId, ct) == MembershipTier.Asociado;
    }
}
