using Humans.Base.Authorization;
using Humans.Users.Contracts;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Auth.Contracts;
using Humans.Google.Contracts;
using Humans.Teams.Contracts;
using Humans.Roles.Contracts;
using Humans.Base.Enums;
using SlotPriority = Humans.Teams.Contracts.SlotPriority;

namespace Humans.Teams.Services;

internal sealed class TeamPageService(
    ITeamManagementService teamService,
    ITeamResourceService teamResourceService,
    ISystemRoleService systemRoleService,
    IPermissionService permissions,
    IUserService users,
    ICurrentUserContext caller,
    IRoleService roles) : ITeamPageService
{
    /// <summary>The signed-in person with a profile; anyone else sees the public pages.</summary>
    private async Task<Guid?> GetViewerAsync(CancellationToken cancellationToken) =>
        caller.UserId is { } userId && await users.GetUserInfoAsync(userId, cancellationToken) is { HasProfile: true }
            ? userId
            : null;

    public async Task<TeamDirectoryResult> GetTeamDirectoryAsync(CancellationToken cancellationToken = default)
    {
        var userId = await GetViewerAsync(cancellationToken);
        var teamsById = await teamService.GetTeamsAsync(cancellationToken);
        if (!userId.HasValue)
        {
            var publicDepartments = teamsById.Values
                .Where(t => !t.IsSystemTeam && !t.IsHidden
                    && t.IsActive
                    && ((t.ParentTeamId is null && t.IsPublicPage)
                        || (t.ParentTeamId is not null && t.IsPromotedToDirectory)))
                .Select(t => CreateDirectorySummary(t, teamsById, userId, canSeeHiddenTeams: false))
                .ToList();

            return new TeamDirectoryResult(
                IsAuthenticated: false,
                CanCreateTeam: false,
                MyTeams: [],
                Departments: publicDepartments,
                SystemTeams: [],
                HiddenTeams: []);
        }

        var isBoardMember = await systemRoleService.IsUserBoardMemberAsync(userId.Value, cancellationToken);
        var isAdmin = await systemRoleService.IsUserAdminAsync(userId.Value, cancellationToken);
        var isTeamsAdmin = await systemRoleService.IsUserTeamsAdminAsync(userId.Value, cancellationToken);
        var canCreateTeam = isAdmin || isTeamsAdmin;
        var canSeeHiddenTeams = canCreateTeam || isBoardMember;

        var visibleTeams = canSeeHiddenTeams
            ? teamsById.Values
            : teamsById.Values.Where(t => !t.IsHidden);

        var directoryTeams = visibleTeams
            .Where(t => t.IsActive)
            .Where(t => t.ParentTeamId is null || t.IsPromotedToDirectory);

        var summaries = directoryTeams
            .Select(t => CreateDirectorySummary(t, teamsById, userId, canSeeHiddenTeams))
            .ToList();

        var myTeams = summaries
            .Where(t => t.IsCurrentUserMember)
            .ToList();

        var departments = summaries
            .Where(t => !t.IsCurrentUserMember && !t.IsSystemTeam && !t.IsHidden)
            .ToList();

        var systemTeams = summaries
            .Where(t => !t.IsCurrentUserMember && t.IsSystemTeam && !t.IsHidden)
            .ToList();

        var hiddenTeams = summaries
            .Where(t => !t.IsCurrentUserMember && t.IsHidden)
            .ToList();

        return new TeamDirectoryResult(
            IsAuthenticated: true,
            CanCreateTeam: canCreateTeam,
            MyTeams: myTeams,
            Departments: departments,
            SystemTeams: systemTeams,
            HiddenTeams: hiddenTeams);
    }

    private static TeamDirectorySummary CreateDirectorySummary(
        TeamInfo team,
        IReadOnlyDictionary<Guid, TeamInfo> teamById,
        Guid? userId,
        bool canSeeHiddenTeams)
    {
        TeamInfo? parent = team.ParentTeamId.HasValue
            && teamById.TryGetValue(team.ParentTeamId.Value, out var resolvedParent)
            && (!resolvedParent.IsHidden || canSeeHiddenTeams)
            ? resolvedParent
            : null;
        var isCurrentUserMember = userId.HasValue && team.Members.Any(m => m.UserId == userId.Value);
        var isCurrentUserCoordinator = userId.HasValue && team.Members.Any(m =>
            m.UserId == userId.Value &&
            m.Role == TeamMemberRole.Coordinator);

        return new TeamDirectorySummary(
            team.Id,
            team.Name,
            team.Description,
            team.Slug,
            team.Members.Count,
            team.IsSystemTeam,
            team.IsHidden,
            team.RequiresApproval,
            isCurrentUserMember,
            isCurrentUserCoordinator,
            parent?.Name,
            parent?.Slug);
    }

    public async Task<IReadOnlyList<TeamSearchHit>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        var hits = await teamService.SearchAsync(query, int.MaxValue, cancellationToken);
        if (hits.Count > 0 || !Guid.TryParse(query, out var teamId) || caller.UserId is not { } viewerId)
            return hits;

        if (await teamService.GetTeamAsync(teamId, cancellationToken) is not { IsHidden: true } team
            || !await CanSeeHiddenTeamsAsync(viewerId, cancellationToken))
            return hits;

        return [new TeamSearchHit(team.Id, team.Name, StringSearchExtensions.ExactNameScore)];
    }

    private async Task<bool> CanSeeHiddenTeamsAsync(Guid userId, CancellationToken cancellationToken) =>
        await systemRoleService.IsUserAdminAsync(userId, cancellationToken)
        || await systemRoleService.IsUserBoardMemberAsync(userId, cancellationToken)
        || await systemRoleService.IsUserTeamsAdminAsync(userId, cancellationToken);

    public async Task<IReadOnlyList<TeamRosterSlotSummary>> GetRosterAsync(
        string? priority,
        string? status,
        string? period,
        CancellationToken cancellationToken = default)
    {
        var teams = await teamService.GetTeamsAsync(cancellationToken);
        var definitions = teams.Values
            .Where(team => team.IsActive && team.SystemTeamType == SystemTeamType.None)
            .SelectMany(team => team.RoleDefinitions ?? [])
            .ToList();
        var slots = new List<TeamRosterSlotSummary>();
        foreach (var definition in definitions)
        {
            for (var slotIndex = 0; slotIndex < definition.SlotCount; slotIndex++)
            {
                var assignment = definition.Assignments.FirstOrDefault(a => a.SlotIndex == slotIndex);
                var slotPriority = slotIndex < definition.Priorities.Count
                    ? definition.Priorities[slotIndex]
                    : SlotPriority.None;

                slots.Add(new TeamRosterSlotSummary(
                    definition.TeamName,
                    definition.TeamSlug,
                    definition.Name,
                    definition.Description,
                    definition.Id,
                    slotIndex + 1,
                    slotPriority.ToString(),
                    definition.Period.ToString(),
                    assignment is not null,
                    assignment?.AssignedUserId,
                    definition.IsPublic));
            }
        }

        IEnumerable<TeamRosterSlotSummary> filtered = slots;

        if (!string.IsNullOrEmpty(priority))
            filtered = filtered.Where(s => string.Equals(s.Priority, priority, StringComparison.OrdinalIgnoreCase));

        if (string.Equals(status, "Open", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(s => !s.IsFilled);
        else if (string.Equals(status, "Filled", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(s => s.IsFilled);

        if (!string.IsNullOrEmpty(period))
            filtered = filtered.Where(s => string.Equals(s.Period, period, StringComparison.OrdinalIgnoreCase));

        return filtered.ToList();
    }

    public async Task<TeamPageDetailResult?> GetTeamPageDetailAsync(
        string slug,
        CancellationToken cancellationToken = default)
    {
        var detail = await GetTeamDetailAsync(slug, cancellationToken);
        if (detail is null)
        {
            return null;
        }

        var members = detail.IsAuthenticated
            ? detail.Members
            : detail.Team.ShowCoordinatorsOnPublicPage
                ? detail.Members.Where(m => m.Role == TeamMemberRole.Coordinator).ToList()
                : [];

        var resources = detail.IsAuthenticated
            ? (await teamResourceService.GetTeamResourcesAsync(detail.Team.Id, cancellationToken))
                .Select(resource => new TeamPageResourceSummary(
                    resource.Name,
                    resource.Url ?? string.Empty,
                    resource.ResourceType,
                    resource.ProvisionedAt))
                .ToList()
            : [];

        var (subteamLeads, subteamMembers) = detail.IsAuthenticated && detail.ChildTeams.Count > 0
            ? await BuildSubteamRollupAsync(detail.ChildTeams, members, cancellationToken)
            : ([], []);

        return detail with
        {
            Members = members,
            Resources = resources,
            SubteamLeads = subteamLeads,
            SubteamMembers = subteamMembers,
        };
    }

    public async Task<IReadOnlyList<MyTeamMembershipSummary>> GetMyTeamMembershipsAsync(
        CancellationToken cancellationToken = default)
    {
        if (caller.UserId is not { } userId)
            return [];

        var teamsById = await teamService.GetTeamsAsync(cancellationToken);
        var teamIds = (await teamService.GetUserTeamMembershipsAsync(userId, cancellationToken))
            .Select(membership => membership.TeamId)
            .ToList();
        if (teamIds.Count == 0) return [];

        var isBoardMember = await systemRoleService.IsUserBoardMemberAsync(userId, cancellationToken);
        var canSeeHiddenTeams = isBoardMember
            || await systemRoleService.IsUserAdminAsync(userId, cancellationToken)
            || await systemRoleService.IsUserTeamsAdminAsync(userId, cancellationToken);

        var result = new List<MyTeamMembershipSummary>(teamIds.Count);
        foreach (var teamId in teamIds)
        {
            if (!teamsById.TryGetValue(teamId, out var team) || (team.IsHidden && !canSeeHiddenTeams))
                continue;

            var membership = team.Members.FirstOrDefault(m => m.UserId == userId);
            if (membership is null)
                continue;

            var canManage = !team.IsSystemTeam && (isBoardMember
                || await permissions.HasAsync(TeamsPermissions.Manage, TeamOwner.Of(team.Id), cancellationToken));

            var pendingCount = 0;
            if (canManage)
            {
                pendingCount += team.PendingRequestCount;
                if (team.ChildTeamIds is not null)
                {
                    foreach (var childId in team.ChildTeamIds)
                    {
                        if (!teamsById.TryGetValue(childId, out var child) || !child.IsActive
                            || (child.IsHidden && !canSeeHiddenTeams))
                            continue;
                        pendingCount += child.PendingRequestCount;
                    }
                }
            }

            var displayName = team.ParentTeamId.HasValue
                && teamsById.TryGetValue(team.ParentTeamId.Value, out var parent)
                && (!parent.IsHidden || canSeeHiddenTeams)
                ? $"{parent.Name} - {team.Name}"
                : team.Name;

            result.Add(new MyTeamMembershipSummary(
                displayName,
                team.Slug,
                team.IsSystemTeam,
                membership.Role,
                membership.JoinedAt,
                CanLeave: !team.IsSystemTeam,
                PendingRequestCount: pendingCount));
        }

        return result;
    }

    internal async Task<TeamPageDetailResult?> GetTeamDetailAsync(
        string slug,
        CancellationToken cancellationToken = default)
    {
        var userId = await GetViewerAsync(cancellationToken);
        // Pending requests stay live reads.
        var teamsById = await teamService.GetTeamsAsync(cancellationToken);
        var team = TeamSlugResolver.Find(teamsById, slug);
        if (team is null)
            return null;

        TeamInfo? parent = team.ParentTeamId.HasValue
            ? teamsById.GetValueOrDefault(team.ParentTeamId.Value)
            : null;

        if (!userId.HasValue)
        {
            var isAnonymouslyVisible = !team.IsHidden && !team.IsSystemTeam
                && ((team.ParentTeamId is null && team.IsPublicPage)
                    || (team.ParentTeamId is not null && team.IsPromotedToDirectory));
            if (!isAnonymouslyVisible)
                return null;

            var coordinators = team.Members
                .Where(m => m.Role == TeamMemberRole.Coordinator)
                .Select(MapTeamPageMemberSummary)
                .ToList();

            return new TeamPageDetailResult(
                Team: MapTeamSummary(team, parent?.IsHidden == true ? null : parent),
                Members: coordinators,
                ChildTeams: EnumerateChildren(team, teamsById)
                    .Where(c => c.IsActive && c.IsPublicPage && !c.IsHidden)
                    .Select(MapTeamLink)
                    .ToList(),
                RoleDefinitions: [],
                Resources: [],
                IsAuthenticated: false,
                IsCurrentUserMember: false,
                IsCurrentUserCoordinator: false,
                CanCurrentUserJoin: false,
                CanCurrentUserLeave: false,
                CanCurrentUserManage: false,
                CanCurrentUserEditTeam: false,
                CurrentUserPendingRequestId: null,
                PendingRequestCount: 0,
                SubteamLeads: [],
                SubteamMembers: []);
        }

        var currentUserId = userId.Value;
        var isCurrentUserMember = team.Members.Any(m => m.UserId == currentUserId);
        var isCurrentUserCoordinator = TeamCoordinatorAccess.IsCoordinatorOfActiveTeam(teamsById, team.Id, currentUserId);

        var isBoardMember = await systemRoleService.IsUserBoardMemberAsync(currentUserId, cancellationToken);
        var isAdmin = await systemRoleService.IsUserAdminAsync(currentUserId, cancellationToken);
        var isTeamsAdmin = await systemRoleService.IsUserTeamsAdminAsync(currentUserId, cancellationToken);
        var canSeeHiddenTeams = isBoardMember || isAdmin || isTeamsAdmin;
        // Board reads every team's admin pages and changes nothing.
        var canManage = await permissions.HasAsync(TeamsPermissions.Manage, TeamOwner.Of(team.Id), cancellationToken);

        if (team.IsHidden && !canSeeHiddenTeams)
            return null;

        var pendingRequest = await teamService.GetUserPendingRequestAsync(team.Id, currentUserId, cancellationToken);
        var pendingRequestCount = canManage || isBoardMember
            ? (await teamService.GetPendingRequestsForTeamAsync(team.Id, cancellationToken)).Count
            : 0;

        return new TeamPageDetailResult(
            Team: MapTeamSummary(team, parent?.IsHidden == true && !canSeeHiddenTeams ? null : parent),
            Members: team.Members
                .Select(MapTeamPageMemberSummary)
                .ToList(),
            ChildTeams: EnumerateChildren(team, teamsById)
                .Where(c => c.IsActive && (!c.IsHidden || canSeeHiddenTeams))
                .Select(MapTeamLink)
                .ToList(),
            RoleDefinitions: team.RoleDefinitions ?? [],
            Resources: [],
            IsAuthenticated: true,
            IsCurrentUserMember: isCurrentUserMember,
            IsCurrentUserCoordinator: isCurrentUserCoordinator,
            CanCurrentUserJoin: team.IsActive && !isCurrentUserMember && !team.IsSystemTeam && pendingRequest is null,
            CanCurrentUserLeave: isCurrentUserMember && !team.IsSystemTeam,
            CanCurrentUserManage: canManage,
            CanCurrentUserEditTeam: isBoardMember || isAdmin || isTeamsAdmin,
            CurrentUserPendingRequestId: pendingRequest?.Id,
            PendingRequestCount: pendingRequestCount,
            SubteamLeads: [],
            SubteamMembers: []);
    }

    private static IEnumerable<TeamInfo> EnumerateChildren(
        TeamInfo team,
        IReadOnlyDictionary<Guid, TeamInfo> teamsById)
    {
        if (team.ChildTeamIds is null || team.ChildTeamIds.Count == 0)
            yield break;
        foreach (var childId in team.ChildTeamIds)
        {
            if (teamsById.TryGetValue(childId, out var child))
                yield return child;
        }
    }

    // The display-name formula matches Team.DisplayName; parent metadata is already filtered for the viewer.
    private static TeamPageTeamSummary MapTeamSummary(TeamInfo team, TeamInfo? parent) =>
        new(
            team.Id,
            parent is not null ? $"{parent.Name} - {team.Name}" : team.Name,
            team.Description,
            team.Slug,
            team.IsActive,
            team.RequiresApproval,
            team.IsSystemTeam,
            team.SystemTeamType,
            team.CreatedAt,
            team.ShowCoordinatorsOnPublicPage,
            team.PageContent,
            (team.CallsToAction ?? []).Where(c => TeamService.IsSafeCallToActionUrl(c.Url)).ToList(),
            team.PageContentUpdatedAt,
            team.PageContentUpdatedByUserId,
            parent is null ? null : MapTeamLink(parent));

    private static TeamPageTeamLink MapTeamLink(TeamInfo team) =>
        new(team.Id, team.Name, team.Slug);

    private static TeamPageMemberSummary MapTeamPageMemberSummary(TeamMemberInfo member) =>
        new(
            UserId: member.UserId,
            DisplayName: member.DisplayName,
            Role: member.Role);

    /// <summary>Other child-team members are deduplicated across child teams.</summary>
    private async Task<(IReadOnlyList<TeamPageChildTeamMemberSummary> Leads, IReadOnlyList<TeamPageChildTeamMemberSummary> Members)>
        BuildSubteamRollupAsync(
            IReadOnlyList<TeamPageTeamLink> childTeams,
            IReadOnlyList<TeamPageMemberSummary> directMembers,
            CancellationToken cancellationToken)
    {
        var directMemberUserIds = new HashSet<Guid>(directMembers.Select(m => m.UserId));
        var addedUserIds = new HashSet<Guid>();

        var teamsById = await teamService.GetTeamsAsync(cancellationToken);
        var publicCoordinatorRoles = (await roles.GetRolesAsync(cancellationToken))
            .Where(r => r.IsCoordinator && r.IsPublic && string.Equals(r.Owner.Kind, TeamOwner.Kind, StringComparison.Ordinal))
            .ToDictionary(r => r.Owner.Id, r => r.Name);

        var leads = new List<TeamPageChildTeamMemberSummary>();
        var rollupMembers = new List<TeamPageChildTeamMemberSummary>();

        // First child wins a repeated human's affiliation and role metadata; preserve that selection order.
        foreach (var child in childTeams.OrderBy(child => child.Name, StringComparer.Ordinal))
        {
            if (!teamsById.TryGetValue(child.Id, out var team))
                continue;
            var managementRoleName = publicCoordinatorRoles.GetValueOrDefault(child.Id)
                ?? team.RoleDefinitions?
                    .Where(d => d.IsManagement && d.IsPublic)
                    // First authored public management-role selector, not display ordering.
                    .OrderBy(d => d.SortOrder)
                    .ThenBy(d => d.Name, StringComparer.CurrentCulture)
                    .FirstOrDefault()?.Name;

            foreach (var cm in team.Members)
            {
                var isCoordinator = cm.Role == TeamMemberRole.Coordinator;

                if (isCoordinator)
                    leads.Add(new TeamPageChildTeamMemberSummary(cm.UserId, child.Name, managementRoleName));

                if (directMemberUserIds.Contains(cm.UserId) || !addedUserIds.Add(cm.UserId))
                    continue;

                rollupMembers.Add(new TeamPageChildTeamMemberSummary(
                    cm.UserId, child.Name, isCoordinator ? managementRoleName : null));
            }
        }

        return (leads, rollupMembers);
    }
}
