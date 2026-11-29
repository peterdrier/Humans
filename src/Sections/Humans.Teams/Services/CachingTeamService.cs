using Microsoft.Extensions.Localization;
using System.Collections.Concurrent;
using Humans.Base.Authorization;
using Humans.Base.Caching;
using Humans.Base.Interfaces;
using Humans.Base.Extensions;
using Humans.Teams.Contracts;
using Humans.Teams.Domain;
using Humans.Base.Enums;
using Humans.Gdpr.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Humans.Users.Contracts;
using Humans.Permissions.Contracts;
using Humans.Roles.Contracts;
using SlotPriority = Humans.Teams.Contracts.SlotPriority;
using RolePeriod = Humans.Teams.Contracts.RolePeriod;

namespace Humans.Teams.Services;

/// <summary>
/// Caches only Teams-owned snapshots; member display fields are resolved through Users on each read. Serves bulk
/// reads, so /Debug/CacheStats records no per-key hits or misses: entry and invalidation counts are the meaningful
/// diagnostics.
/// </summary>
internal sealed class CachingTeamService(
    IServiceScopeFactory scopeFactory,
    ILogger<CachingTeamService> logger,
    IStringLocalizer<TeamsResource> localizer) : TrackedCache<Guid, TeamReadSnapshot>("Team.TeamInfo", warmOnStartup: true, logger),
    ITeamManagementService, ITeamSeeding, IUserMerge, IUserDataContributor, IEntityNameContributor, IOwnerKind, IRoleOwner,
    IPermissionSource
{
    public const string InnerServiceKey = "team-inner";

    /// <summary>
    /// Inverse of the primary cache, rebuilt from scratch by every warm. Invalidation drops both, so they stay
    /// consistent without per-mutation diffing. Written only during warmup; readers iterate without locking.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, HashSet<Guid>> _teamIdsByUserId = new();

    public Task<TeamUpdateResult> CreateTeamWithGoogleGroupAsync(
        string name,
        string? description,
        bool requiresApproval,
        Guid? parentTeamId = null,
        string? googleGroupPrefix = null,
        bool isHidden = false,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.CreateTeamWithGoogleGroupAsync(
            name, description, requiresApproval, parentTeamId, googleGroupPrefix, isHidden, cancellationToken));

    public Task<TeamUpdateResult> UpdateTeamWithGoogleGroupAsync(
        Guid teamId,
        string name,
        string? description,
        bool requiresApproval,
        bool isActive,
        Guid? parentTeamId = null,
        string? googleGroupPrefix = null,
        string? customSlug = null,
        bool? hasBudget = null,
        bool? isHidden = null,
        bool? isSensitive = null,
        bool? isPromotedToDirectory = null,
        bool? earlyEntryEnabled = null,
        bool confirmGroupReactivation = false,
        Guid? confirmedInactiveGroupResourceId = null,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.UpdateTeamWithGoogleGroupAsync(
            teamId, name, description, requiresApproval, isActive, parentTeamId,
            googleGroupPrefix, customSlug, hasBudget, isHidden, isSensitive,
            isPromotedToDirectory, earlyEntryEnabled, confirmGroupReactivation, confirmedInactiveGroupResourceId, cancellationToken));

    public Task<Team> CreateTeamAsync(
        string name,
        string? description,
        bool requiresApproval,
        Guid? parentTeamId = null,
        string? googleGroupPrefix = null,
        bool isHidden = false,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.CreateTeamAsync(
            name, description, requiresApproval, parentTeamId, googleGroupPrefix, isHidden, cancellationToken));

    public async Task<TeamInfo?> GetTeamAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        var teamsById = await GetTeamsByIdAsync(cancellationToken);
        return teamsById.GetValueOrDefault(teamId);
    }

    public async Task<TeamInfo?> GetTeamBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        // Same canonical and custom slug semantics as the team page.
        var teamsById = await GetTeamsByIdAsync(cancellationToken);
        return TeamSlugResolver.Find(teamsById, slug);
    }

    public async Task<IReadOnlyDictionary<Guid, TeamInfo>> GetTeamsAsync(
        CancellationToken cancellationToken = default) =>
        await GetTeamsByIdAsync(cancellationToken);

    /// <summary>Ids Teams doesn't own are absent.</summary>
    public async Task<IReadOnlyDictionary<Guid, EntityName>> ResolveNamesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, EntityName>();

        var teams = await GetTeamsByIdAsync(ct);
        var result = new Dictionary<Guid, EntityName>();
        foreach (var id in ids)
        {
            if (teams.TryGetValue(id, out var team))
                result[id] = new EntityName(team.Name, team.Slug);
        }
        return result;
    }

    string IOwnerKind.Kind => TeamOwner.Kind;

    string IRoleOwner.Kind => TeamOwner.Kind;

    public async Task<IReadOnlyList<OwnerNode>> GetOwnersAsync(CancellationToken ct = default) =>
        (await GetTeamSnapshotsAsync(ct)).Values
            .Select(s => new OwnerNode(s.Team.Id, s.Team.ParentTeamId, s.Team.IsActive, s.Team.IsSystemTeam))
            .ToList();

    /// <summary>
    /// Temporary, until the old roles retire: holders of a team's old management role hold everything on it. Moved
    /// coordinators hold through Roles, so taking one out there takes the rights at once. Permissions reaches down the
    /// tree and skips system and inactive teams.
    /// </summary>
    public async Task<IReadOnlyList<Holding>> GetHoldingsAsync(Guid userId, CancellationToken ct = default) =>
        (await GetTeamsByIdAsync(ct)).Values
            .Where(t => t.ManagementRoleHolderUserIds?.Contains(userId) == true)
            .Select(t => new Holding(new Owner(TeamOwner.Kind, t.Id), IsCoordinator: true, []))
            .ToList();

    /// <summary>System teams take no roles: their membership is computed, so a role could outlive it.</summary>
    public async Task<string?> EnsureMemberAsync(Guid ownerId, Guid userId, Guid actorUserId, CancellationToken ct = default)
    {
        if (!(await GetTeamSnapshotsAsync(ct)).TryGetValue(ownerId, out var snapshot))
            return localizer["Teams_NotFound"].Value;
        if (snapshot.Team.IsSystemTeam)
            return localizer["Teams_Roles_SystemTeam"].Value;
        if (!snapshot.Team.IsActive)
            return localizer["Teams_Roles_InactiveTeam"].Value;
        if (snapshot.Members.Any(m => m.UserId == userId))
            return null;

        var added = await AddMemberToTeamAsync(ownerId, userId, actorUserId, ct);
        if (added.Succeeded)
            return null;
        return added.ErrorKey is { } key ? localizer[key].Value : added.Refusal;
    }

    public async Task<IReadOnlyList<RoleOwnerInfo>> ListAsync(CancellationToken ct = default) =>
        (await GetTeamSnapshotsAsync(ct)).Values
            .Select(s => new RoleOwnerInfo(s.Team.Id, s.Team.Slug, s.Team.Name, s.Team.IsHidden, $"/Teams/{s.Team.Slug}"))
            .ToList();

    public async Task<IReadOnlyList<TeamSearchHit>> SearchAsync(
        string query, int max,
        CancellationToken cancellationToken = default)
    {
        // Served entirely from the cache: search must never hit the database.
        if (string.IsNullOrWhiteSpace(query) || max <= 0)
            return [];

        var teamsById = await GetTeamsByIdAsync(cancellationToken);

        // A pasted GUID jumps straight to that team, whatever its visibility.
        if (Guid.TryParse(query, out var id))
        {
            return teamsById.TryGetValue(id, out var byId)
                ? [new TeamSearchHit(byId.Id, byId.Name, StringSearchExtensions.ExactNameScore)]
                : [];
        }

        var trimmed = query.Trim();
        return teamsById.Values
            .Where(t => t.IsActive && !t.IsHidden
                && t.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .Select(t => new TeamSearchHit(t.Id, t.Name, t.Name.NameMatchScore(trimmed)))
            .OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(hit => hit.TeamId)
            .Take(max)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserTeamMembershipInfo>> GetUserTeamMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureWarmedAsync(cancellationToken);

        if (!_teamIdsByUserId.TryGetValue(userId, out var teamIds) || teamIds.Count == 0)
            return [];

        var snapshot = AsReadOnlyDictionary;
        var result = new List<UserTeamMembershipInfo>(teamIds.Count);
        foreach (var teamId in teamIds)
        {
            if (!snapshot.TryGetValue(teamId, out var team))
                continue;

            var membership = team.Members.FirstOrDefault(m => m.UserId == userId);
            if (membership is null)
                continue;

            result.Add(new UserTeamMembershipInfo(
                team.Team.Id, team.Team.Name, membership.Role)
            {
                IsActive = team.Team.IsActive,
                IsHidden = team.Team.IsHidden,
                SystemTeamType = team.Team.SystemTeamType
            });
        }

        return result;
    }

    public Task<TeamUpdateResult> UpdateTeamAsync(
        Guid teamId,
        string name,
        string? description,
        bool requiresApproval,
        bool isActive,
        Guid? parentTeamId = null,
        string? googleGroupPrefix = null,
        string? customSlug = null,
        bool? hasBudget = null,
        bool? isHidden = null,
        bool? isSensitive = null,
        bool? isPromotedToDirectory = null,
        bool? earlyEntryEnabled = null,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.UpdateTeamAsync(
            teamId, name, description, requiresApproval, isActive, parentTeamId,
            googleGroupPrefix, customSlug, hasBudget, isHidden, isSensitive,
            isPromotedToDirectory, earlyEntryEnabled, cancellationToken));

    // Early-entry grants don't touch the team cache.

    public Task<IReadOnlyList<TeamEarlyEntryGrantInfo>> GetEarlyEntryGrantsForTeamAsync(Guid teamId, CancellationToken ct = default)
        => WithInnerAsync(inner => inner.GetEarlyEntryGrantsForTeamAsync(teamId, ct));

    public Task<TeamEarlyEntryMutationResult> AddEarlyEntryGrantAsync(Guid teamId, Guid userId, LocalDate entryDate, string projectName, Guid actorUserId, Guid eventSettingsId, CancellationToken ct = default)
        => WithInnerAsync(inner => inner.AddEarlyEntryGrantAsync(teamId, userId, entryDate, projectName, actorUserId, eventSettingsId, ct));

    public Task<TeamEarlyEntryMutationResult> EditEarlyEntryGrantAsync(Guid teamId, Guid grantId, LocalDate entryDate, string projectName, Guid actorUserId, Guid eventSettingsId, CancellationToken ct = default)
        => WithInnerAsync(inner => inner.EditEarlyEntryGrantAsync(teamId, grantId, entryDate, projectName, actorUserId, eventSettingsId, ct));

    public Task<TeamEarlyEntryMutationResult> RemoveEarlyEntryGrantAsync(Guid teamId, Guid grantId, Guid actorUserId, CancellationToken ct = default)
        => WithInnerAsync(inner => inner.RemoveEarlyEntryGrantAsync(teamId, grantId, actorUserId, ct));

    public Task<TeamDeactivationResult> DeleteTeamAsync(Guid teamId, Guid actorUserId, CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.DeleteTeamAsync(teamId, actorUserId, cancellationToken), static result => result.Succeeded);

    public Task<TeamDeactivationResult> EraseMembersAsync(Guid teamId, Guid actorUserId, CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.EraseMembersAsync(teamId, actorUserId, cancellationToken), static result => result.Succeeded);

    public Task<int> RetireGovernanceBodyTeamsAsync(Guid actorUserId, CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.RetireGovernanceBodyTeamsAsync(actorUserId, cancellationToken), static retired => retired > 0);

    public Task<int> RemoveGovernanceBodyRolesAsync(Guid actorUserId, CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.RemoveGovernanceBodyRolesAsync(actorUserId, cancellationToken), static removed => removed > 0);

    public Task<IReadOnlyList<RoleMoveRow>> GetRoleMoveRowsAsync(CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetRoleMoveRowsAsync(cancellationToken));

    public Task<int> MoveRolesAsync(Guid actorUserId, CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.MoveRolesAsync(actorUserId, cancellationToken));

    public Task<TeamJoinResult> JoinTeamAsync(
        Guid teamId,
        Guid userId,
        string? message,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.JoinTeamAsync(teamId, userId, message, cancellationToken));

    public Task<TeamMembershipMutationResult> LeaveTeamAsync(
        Guid teamId,
        Guid userId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.LeaveTeamAsync(teamId, userId, cancellationToken));

    public Task<TeamMembershipMutationResult> WithdrawJoinRequestAsync(
        Guid requestId,
        Guid userId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.WithdrawJoinRequestAsync(requestId, userId, cancellationToken));

    public Task<TeamJoinReviewResult> ApproveJoinRequestAsync(
        Guid requestId,
        Guid approverUserId,
        string? notes,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.ApproveJoinRequestAsync(
            requestId, approverUserId, notes, cancellationToken));

    public Task<TeamJoinReviewResult> RejectJoinRequestAsync(
        Guid requestId,
        Guid approverUserId,
        string? reason,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.RejectJoinRequestAsync(requestId, approverUserId, reason, cancellationToken));

    public Task<IReadOnlyList<TeamJoinRequestSnapshot>> GetPendingRequestsForTeamAsync(
        Guid teamId,
        CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetPendingRequestsForTeamAsync(teamId, cancellationToken));

    public Task<IReadOnlyList<TeamJoinRequestSnapshot>> GetPendingRequestsForUserAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetPendingRequestsForUserAsync(userId, cancellationToken));

    public Task<TeamJoinRequestSnapshot?> GetUserPendingRequestAsync(
        Guid teamId,
        Guid userId,
        CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetUserPendingRequestAsync(teamId, userId, cancellationToken));

    public async Task<bool> IsUserCoordinatorOfTeamAsync(
        Guid teamId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var teamsById = await GetTeamsByIdAsync(cancellationToken);
        return TeamCoordinatorAccess.IsCoordinatorOfActiveTeam(teamsById, teamId, userId);
    }

    public Task<TeamMemberRemovalResult> RemoveMemberAsync(
        Guid teamId,
        Guid userId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.RemoveMemberAsync(
            teamId, userId, actorUserId, cancellationToken));

    public Task<(bool Updated, string? PreviousPrefix)> SetGoogleGroupPrefixAsync(
        Guid teamId,
        string? prefix,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.SetGoogleGroupPrefixAsync(teamId, prefix, cancellationToken), static result => result.Updated);

    public Task<IReadOnlyList<AdminTeamSummary>> GetAdminTeamListAsync(CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetAdminTeamListAsync(cancellationToken));

    public Task<TeamJoinReviewResult> AddMemberToTeamAsync(
        Guid teamId,
        Guid targetUserId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.AddMemberToTeamAsync(
            teamId, targetUserId, actorUserId, cancellationToken));

    public Task SetMemberRoleAsync(
        Guid teamId,
        Guid userId,
        TeamMemberRole role,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.SetMemberRoleAsync(teamId, userId, role, actorUserId, cancellationToken));

    public Task<TeamPageUpdateResult> UpdateTeamPageContentAsync(
        Guid teamId,
        string? pageContent,
        IReadOnlyList<TeamPageCallToActionInput> callsToAction,
        bool isPublicPage,
        bool showCoordinatorsOnPublicPage,
        Guid updatedByUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.UpdateTeamPageContentAsync(
            teamId, pageContent, callsToAction, isPublicPage,
            showCoordinatorsOnPublicPage, updatedByUserId, cancellationToken));

    public Task<TeamRoleDefinitionMutationResult> CreateRoleDefinitionAsync(
        Guid teamId,
        string name,
        string? description,
        int slotCount,
        List<SlotPriority> priorities,
        int sortOrder,
        RolePeriod period,
        Guid actorUserId,
        bool isPublic = true,
        int? estimatedHours = null,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.CreateRoleDefinitionAsync(
            teamId, name, description, slotCount, priorities, sortOrder,
            period, actorUserId, isPublic, estimatedHours, cancellationToken), static result => result.Succeeded);

    public Task<TeamRoleDefinitionMutationResult> UpdateRoleDefinitionAsync(
        Guid roleDefinitionId,
        string name,
        string? description,
        int slotCount,
        List<SlotPriority> priorities,
        int sortOrder,
        bool? isManagement,
        RolePeriod period,
        Guid actorUserId,
        bool isPublic = true,
        int? estimatedHours = null,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.UpdateRoleDefinitionAsync(
            roleDefinitionId, name, description, slotCount, priorities, sortOrder,
            isManagement, period, actorUserId, isPublic, estimatedHours, cancellationToken), static result => result.Succeeded);

    public Task<TeamRoleDefinitionMutationResult> DeleteRoleDefinitionAsync(
        Guid roleDefinitionId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.DeleteRoleDefinitionAsync(roleDefinitionId, actorUserId, cancellationToken), static result => result.Succeeded);

    public Task<TeamRoleDefinitionMutationResult> ToggleRoleIsManagementAsync(
        Guid roleDefinitionId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.ToggleRoleIsManagementAsync(
            roleDefinitionId, actorUserId, cancellationToken), static result => result.Succeeded);

    public async Task<IReadOnlyList<TeamRoleDefinitionSnapshot>> GetRoleDefinitionsAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        // Role administration includes inactive and system teams.
        var teamsById = await GetTeamsByIdAsync(cancellationToken);
        if (!teamsById.TryGetValue(teamId, out var team) || team.RoleDefinitions is null)
            return [];
        return team.RoleDefinitions;
    }

    public Task<TeamRoleAssignmentMutationResult> AssignToRoleAsync(
        Guid roleDefinitionId,
        Guid targetUserId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.AssignToRoleAsync(
            roleDefinitionId, targetUserId, actorUserId, cancellationToken), result => result.Succeeded);

    public Task<TeamRoleAssignmentMutationResult> UnassignFromRoleAsync(
        Guid roleDefinitionId,
        Guid teamMemberId,
        Guid actorUserId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.UnassignFromRoleAsync(
            roleDefinitionId, teamMemberId, actorUserId, cancellationToken), result => result.Succeeded);

    public async Task<IReadOnlyList<Guid>> GetUserCoordinatedTeamIdsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var teamsById = await GetTeamsByIdAsync(cancellationToken);
        var result = new HashSet<Guid>();
        foreach (var team in teamsById.Values)
        {
            if (team.SystemTeamType != SystemTeamType.None)
                continue;

            if (team.Members.Any(m => m.UserId == userId && m.Role == TeamMemberRole.Coordinator))
            {
                result.Add(team.Id);
                continue;
            }

            if (team.ManagementRoleHolderUserIds?.Contains(userId) == true)
                result.Add(team.Id);
        }
        return result.ToList();
    }

    public Task EnqueueGoogleResyncForUserTeamsAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.EnqueueGoogleResyncForUserTeamsAsync(userId, cancellationToken));

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, TeamInfo>> GetTeamsWithParentsAsync(
        IReadOnlyCollection<Guid> teamIds,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await GetTeamsByIdAsync(cancellationToken);
        var result = new Dictionary<Guid, TeamInfo>();
        foreach (var teamId in teamIds)
        {
            if (!snapshot.TryGetValue(teamId, out var team))
                continue;
            result[teamId] = team;
            if (team.ParentTeamId is { } parentTeamId
                && snapshot.TryGetValue(parentTeamId, out var parent))
            {
                result[parentTeamId] = parent;
            }
        }
        return result;
    }

    // ITeamSeeding is implemented explicitly: the internal members of the same names return entities, which can't
    // leave the assembly.

    async Task<TeamInfo> ITeamSeeding.CreateTeamAsync(
        string name,
        string? description,
        bool requiresApproval,
        Guid? parentTeamId,
        string? googleGroupPrefix,
        bool isHidden,
        CancellationToken cancellationToken)
    {
        var team = await CreateTeamAsync(
            name, description, requiresApproval, parentTeamId, googleGroupPrefix, isHidden,
            cancellationToken);
        return await GetTeamAsync(team.Id, cancellationToken)
            ?? throw new InvalidOperationException($"Team {team.Id} missing from the cache after creation");
    }

    async Task ITeamSeeding.UpdateTeamAsync(
        Guid teamId,
        string name,
        string? description,
        bool requiresApproval,
        bool isActive,
        Guid? parentTeamId,
        string? googleGroupPrefix,
        string? customSlug,
        bool? hasBudget,
        bool? isHidden,
        bool? isSensitive,
        bool? isPromotedToDirectory,
        bool? earlyEntryEnabled,
        CancellationToken cancellationToken)
    {
        var result = await UpdateTeamAsync(
            teamId, name, description, requiresApproval, isActive, parentTeamId, googleGroupPrefix,
            customSlug, hasBudget, isHidden, isSensitive, isPromotedToDirectory, earlyEntryEnabled,
            cancellationToken);
        result.RequireSuccess();
    }

    Task ITeamSeeding.AddSeededMemberAsync(
        Guid teamId,
        Guid userId,
        TeamMemberRole role,
        Instant joinedAt,
        CancellationToken cancellationToken) =>
        AddSeededMemberAsync(teamId, userId, role, joinedAt, cancellationToken);

    public Task<TeamMember> AddSeededMemberAsync(
        Guid teamId,
        Guid userId,
        TeamMemberRole role,
        Instant joinedAt,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.AddSeededMemberAsync(
            teamId, userId, role, joinedAt, cancellationToken));

    public async Task<IReadOnlyCollection<Guid>> GetEffectiveBudgetCoordinatorTeamIdsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var teamsById = await GetTeamsByIdAsync(cancellationToken);
        var departments = new HashSet<Guid>();
        foreach (var team in teamsById.Values)
        {
            if (team.ParentTeamId.HasValue)
                continue;

            if (team.Members.Any(m => m.UserId == userId && m.Role == TeamMemberRole.Coordinator)
                || team.ManagementRoleHolderUserIds?.Contains(userId) == true)
            {
                departments.Add(team.Id);
            }
        }

        if (departments.Count == 0)
            return departments;

        var result = new HashSet<Guid>(departments);
        foreach (var team in teamsById.Values)
        {
            if (team.IsActive
                && team.ParentTeamId.HasValue
                && departments.Contains(team.ParentTeamId.Value))
            {
                result.Add(team.Id);
            }
        }
        return result;
    }

    public void InvalidateActiveTeamsCache() => InvalidateTeamsCache();

    private void InvalidateTeamsCache() => Clear();

    public Task<int> RevokeAllMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.RevokeAllMembershipsAsync(userId, cancellationToken), static result => result > 0);

    public Task<IReadOnlyList<TeamRoleReconciliationMembership>> GetActiveMembershipsForRoleReconciliationAsync(
        CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetActiveMembershipsForRoleReconciliationAsync(cancellationToken));

    public Task<IReadOnlyList<Guid>> ApplyMemberRoleChangesAsync(
        IReadOnlyCollection<(Guid TeamMemberId, TeamMemberRole Role)> changes,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.ApplyMemberRoleChangesAsync(changes, cancellationToken), static result => result.Count > 0);

    public Task<bool> ApplySystemTeamMembershipDeltaAsync(
        Guid teamId,
        IReadOnlyCollection<Guid> userIdsToAdd,
        IReadOnlyCollection<Guid> userIdsToRemove,
        Instant now,
        CancellationToken cancellationToken = default) =>
        MutateAsync(inner => inner.ApplySystemTeamMembershipDeltaAsync(
            teamId, userIdsToAdd, userIdsToRemove, now, cancellationToken), static result => result);

    public async Task ReassignAsync(
        Guid mergedFromUserId,
        Guid mergedToUserId,
        Guid actorUserId,
        Instant now,
        CancellationToken ct)
    {
        try
        {
            await WithInnerMergeAsync(inner => inner.ReassignAsync(
                mergedFromUserId, mergedToUserId, actorUserId, now, ct));
        }
        finally
        {
            InvalidateTeamsCache();
        }
    }

    // Static table: the erasure-coverage architecture test reads it from an uninitialized instance.
    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [TeamService.TeamMemberships] =
                "Partially retained: the membership row (team, role, joined/left dates, keyed to " +
                "the user id the Users section tombstones) is the association's record of who " +
                "worked on what — Ley Orgánica 1/2002 Art. 14, GDPR Art. 17(3)(b). Every still-" +
                "active membership is ended immediately.",
            [TeamService.TeamJoinRequests] = null,
            [TeamService.TeamEarlyEntry] = null
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct) =>
        WithInnerAsync(inner => inner.ContributeForUserAsync(userId, ct));

    /// <summary>Evicts even when a later step of the inner erase throws.</summary>
    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        MutateAsync(inner => inner.EraseForUserAsync(userId, ct));

    private async Task<IReadOnlyDictionary<Guid, TeamInfo>> GetTeamsByIdAsync(CancellationToken ct)
    {
        var teams = await GetTeamSnapshotsAsync(ct);
        return await ResolveTeamMembersAsync(teams, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, TeamReadSnapshot>> GetTeamSnapshotsAsync(CancellationToken ct = default)
    {
        await EnsureWarmedAsync(ct);
        return AsReadOnlyDictionary;
    }

    public Task<IReadOnlyDictionary<Guid, TeamInfo>> ResolveTeamMembersAsync(
        IReadOnlyDictionary<Guid, TeamReadSnapshot> teams, CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.ResolveTeamMembersAsync(teams, ct));

    protected override async Task WarmAllAsync(Action<Guid, TeamReadSnapshot> publish, CancellationToken ct)
    {
        var teams = await WithInnerAsync(inner => inner.GetTeamSnapshotsAsync(ct));

        foreach (var (teamId, team) in teams)
            publish(teamId, team);

        _teamIdsByUserId.Clear();
        foreach (var team in teams.Values)
        {
            foreach (var member in team.Members)
            {
                var set = _teamIdsByUserId.GetOrAdd(member.UserId, static _ => new HashSet<Guid>());
                set.Add(team.Team.Id);
            }
        }
    }

    // A write can commit before later audit/provisioning work fails. An exception must
    // evict the read model too; a completed no-op keeps its existing invalidation policy.
    private async Task<TResult> MutateAsync<TResult>(
        Func<ITeamManagementService, Task<TResult>> action,
        Func<TResult, bool>? changed = null)
    {
        var invalidate = true;
        try
        {
            var result = await WithInnerAsync(action);
            invalidate = changed?.Invoke(result) ?? true;
            return result;
        }
        finally
        {
            if (invalidate)
                InvalidateTeamsCache();
        }
    }

    private async Task MutateAsync(Func<ITeamManagementService, Task> action)
    {
        try
        {
            await WithInnerAsync(action);
        }
        finally
        {
            InvalidateTeamsCache();
        }
    }

    private async Task<TResult> WithInnerAsync<TResult>(Func<ITeamManagementService, Task<TResult>> action)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<ITeamManagementService>(InnerServiceKey);
        return await action(inner);
    }

    private async Task WithInnerAsync(Func<ITeamManagementService, Task> action)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<ITeamManagementService>(InnerServiceKey);
        await action(inner);
    }

    private async Task WithInnerMergeAsync(Func<IUserMerge, Task> action)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<IUserMerge>(InnerServiceKey);
        await action(inner);
    }
}
