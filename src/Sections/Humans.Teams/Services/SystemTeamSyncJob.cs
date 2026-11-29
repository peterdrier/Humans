using Humans.Consent.Contracts;
using Humans.Base.Extensions;
using Humans.Google.Contracts;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Humans.Base.Interfaces;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Teams.Contracts;
using Humans.Camps.Contracts;
using Humans.Base.Constants;
using Humans.Base.Enums;
using Humans.Users.Contracts;
using Humans.Roles.Contracts;

namespace Humans.Teams.Services;

/// <summary>
/// Every write lands in Teams' own tables through the service's bulk-apply members, never the repository; other
/// sections are eligibility inputs and downstream effects only.
/// </summary>
[DisableConcurrentExecution(timeoutInSeconds: 300)]
internal sealed class SystemTeamSyncJob(
    ITeamManagementService teamService,
    IUserService userService,
    ICampLeadDirectory campLeadDirectory,
    IServiceProvider serviceProvider,
    IGoogleSyncWrite googleSyncService,
    IGoogleGroupSync googleGroupSync,
    IGoogleDriveActivityClient googleClient,
    IAuditLogService auditLogService,
    IEmailService emailService,
    TeamsEmails emailMessages,
    IHumansMetrics metrics,
    ILogger<SystemTeamSyncJob> logger,
    IClock clock) : ISystemTeamSync
{
    // Lazy via IServiceProvider to break DI cycles: these services depend on ISystemTeamSync.

    private ITeamResourceService TeamResourceService =>
        serviceProvider.GetRequiredService<ITeamResourceService>();

    private IConsentService ConsentService =>
        serviceProvider.GetRequiredService<IConsentService>();

    private IRoleService RoleService =>
        serviceProvider.GetRequiredService<IRoleService>();

    public async Task<SyncReport> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Starting system team sync at {Time}", clock.GetCurrentInstant());
        var report = new SyncReport();

        try
        {
            // Sequential: coordinator reconciliation must land before the Coordinators sync.
            await SyncVolunteersTeamAsync(report, cancellationToken);
            await ReconcileCoordinatorRolesAsync(report, cancellationToken);
            await SyncCoordinatorsTeamAsync(report, cancellationToken);
            await SyncBarrioLeadsTeamAsync(report, cancellationToken);

            // Without credentials the group reconciler runs against in-memory stubs and would record successful
            // sync-log rows.
            if (googleClient.IsConfigured)
            {
                await googleGroupSync.ReconcileAllAsync(SyncAction.Execute, cancellationToken, GoogleSyncSource.SystemTeamSync);
            }
            else
            {
                logger.LogInformation("Skipping Google Group reconcile after system team sync because Google Workspace is not configured");
            }

            metrics.RecordJobRun("system_team_sync", "success");
            logger.LogInformation("Completed system team sync");
        }
        catch (Exception ex)
        {
            metrics.RecordJobRun("system_team_sync", "failure");
            logger.LogError(ex, "Error during system team sync");
            throw;
        }

        return report;
    }

    /// <summary>
    /// TeamMember.Role is Coordinator exactly when the member holds an IsManagement role assignment or sits in the
    /// team's coordinator role in Roles.
    /// </summary>
    public async Task ReconcileCoordinatorRolesAsync(SyncReport? report = null, CancellationToken cancellationToken = default)
    {
        logger.LogDebug("Reconciling coordinator roles with IsManagement assignments");
        var step = new SyncStepResult("Coordinator Role Reconciliation");

        var memberships = await teamService
            .GetActiveMembershipsForRoleReconciliationAsync(cancellationToken);
        var rolesCoordinators = (await RoleService.GetRolesAsync(cancellationToken))
            .Where(r => r.IsCoordinator && string.Equals(r.Owner.Kind, TeamOwner.Kind, StringComparison.Ordinal))
            .SelectMany(r => r.Holders.Select(h => (TeamId: r.Owner.Id, h.UserId)))
            .ToHashSet();
        bool Coordinates(TeamRoleReconciliationMembership tm) =>
            tm.HasManagementRoleAssignment || rolesCoordinators.Contains((tm.TeamId, tm.UserId));

        var shouldBeCoordinator = memberships
            .Where(tm =>
                tm.Role == TeamMemberRole.Member &&
                Coordinates(tm))
            .ToList();

        var shouldBeMember = memberships
            .Where(tm =>
                tm.Role == TeamMemberRole.Coordinator &&
                tm.SystemTeamType == SystemTeamType.None &&
                !Coordinates(tm))
            .ToList();

        if (shouldBeCoordinator.Count == 0 && shouldBeMember.Count == 0)
        {
            report?.Steps.Add(step);
            return;
        }

        var affectedUserIds = shouldBeCoordinator.Select(tm => tm.UserId)
            .Concat(shouldBeMember.Select(tm => tm.UserId));
        var userNamesById = await userService.GetUserInfosAsync(affectedUserIds, cancellationToken);

        var plannedChanges = shouldBeCoordinator
            .Select(member => (Member: member, Role: TeamMemberRole.Coordinator))
            .Concat(shouldBeMember.Select(member => (Member: member, Role: TeamMemberRole.Member)))
            .ToList();
        var changedMemberIds = (await teamService.ApplyMemberRoleChangesAsync(
            plannedChanges.Select(change => (change.Member.TeamMemberId, change.Role)).ToList(), cancellationToken))
            .ToHashSet();

        foreach (var change in plannedChanges.Where(change => changedMemberIds.Contains(change.Member.TeamMemberId)))
        {
            var member = change.Member;
            var userName = userNamesById.TryGetValue(member.UserId, out var user)
                ? user.BurnerName : member.UserId.ToString();
            if (change.Role == TeamMemberRole.Coordinator)
            {
                step.Fixed(member.UserId, userName, $"Promoted to Coordinator on {member.TeamName}");
                logger.LogInformation(
                    "Reconciled {UserName} to Coordinator on team {TeamId} (had IsManagement role assignment)",
                    userName, member.TeamId);
            }
            else
            {
                step.Fixed(member.UserId, userName, $"Demoted to Member on {member.TeamName} (no IsManagement role)");
                logger.LogInformation(
                    "Reconciled {UserName} to Member on team {TeamId} (no IsManagement role assignment)",
                    userName, member.TeamId);
            }

            await auditLogService.LogAsync(
                TeamsAuditActions.TeamMemberRoleChanged, "Team", member.TeamId,
                $"Set member role to {change.Role} by system sync",
                nameof(SystemTeamSyncJob), member.UserId, AuditSubjectTypes.User);
        }

        report?.Steps.Add(step);
    }

    public async Task SyncVolunteersTeamAsync(SyncReport? report = null, CancellationToken cancellationToken = default)
    {
        logger.LogDebug("Syncing Volunteers team");
        var step = new SyncStepResult("Volunteers");

        var team = await GetSystemTeamSnapshotAsync(SystemTeamType.Volunteers, cancellationToken);
        if (team is null)
        {
            logger.LogWarning("Volunteers system team not found");
            report?.Steps.Add(step);
            return;
        }

        // Admission is name + consents. A Flagged review is an audit annotation, not a gate; suspension and a recorded
        // rejection are the kick-out levers. IsApproved is not consulted.
        var reviews = await ConsentService.GetConsentReviewsAsync(cancellationToken);
        var candidateIds = (await userService.GetAllUserInfosAsync(cancellationToken).ConfigureAwait(false))
            .Where(u => u.HasRequiredNameFields
                && !u.IsSuspended
                && !(reviews.TryGetValue(u.Id, out var review) && review.IsRejected))
            .Select(u => u.Id)
            .ToList();

        var eligibleSet = await ConsentService.GetConsentedUsersForTeamAsync(
            candidateIds, SystemTeamIds.Volunteers, cancellationToken);

        await SyncTeamMembershipAsync(team, eligibleSet.ToList(), cancellationToken, step: step);
        report?.Steps.Add(step);
    }

    public async Task SyncCoordinatorsTeamAsync(SyncReport? report = null, CancellationToken cancellationToken = default)
    {
        logger.LogDebug("Syncing Coordinators team");
        var step = new SyncStepResult("Coordinators");

        var team = await GetSystemTeamSnapshotAsync(SystemTeamType.Coordinators, cancellationToken);
        if (team is null)
        {
            logger.LogWarning("Coordinators system team not found");
            report?.Steps.Add(step);
            return;
        }

        var teamsById = await teamService.GetTeamsAsync(cancellationToken);
        var leadUserIds = teamsById.Values
            .Where(t => t.IsActive && !t.IsSystemTeam && t.ParentTeamId is null)
            .SelectMany(t => t.Members.Where(m => m.Role == TeamMemberRole.Coordinator).Select(m => m.UserId))
            .Distinct()
            .ToList();

        var eligibleSet = await ConsentService.GetConsentedUsersForTeamAsync(
            leadUserIds, SystemTeamIds.Coordinators, cancellationToken);

        await SyncTeamMembershipAsync(team, eligibleSet.ToList(), cancellationToken, step: step);
        report?.Steps.Add(step);
    }

    public Task SyncMembershipForUserAsync(
        Guid userId,
        SystemTeamType teamType,
        CancellationToken cancellationToken = default)
    {
        // Callers may run this inside their own committed mutation, before the caching decorator invalidates, so
        // drop the cache for the eligibility reads below.
        teamService.InvalidateActiveTeamsCache();

        return teamType switch
        {
            SystemTeamType.Volunteers => SyncVolunteersMembershipForUserAsync(userId, cancellationToken),
            SystemTeamType.Coordinators => SyncCoordinatorsMembershipForUserAsync(userId, cancellationToken),
            SystemTeamType.BarrioLeads => SyncBarrioLeadsMembershipForUserAsync(userId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(teamType), teamType, "System team does not support per-user sync.")
        };
    }

    /// <summary>Coordinator review (<c>ConsentReviewInfo.IsApproved</c>) annotates; it doesn't gate.</summary>
    private async Task SyncVolunteersMembershipForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var team = await GetSystemTeamSnapshotAsync(SystemTeamType.Volunteers, cancellationToken);
        if (team is null)
        {
            logger.LogWarning("Volunteers system team not found");
            return;
        }

        var info = await userService.GetUserInfoAsync(userId, cancellationToken);
        if (info is not null)
            userId = info.Id; // the live id the read describes

        var isEligible = info is { HasRequiredNameFields: true, IsSuspended: false }
            && !(await ConsentService.GetConsentReviewAsync(userId, cancellationToken)).IsRejected
            && await ConsentService.HasAllRequiredConsentsForTeamAsync(userId, SystemTeamIds.Volunteers, cancellationToken);

        var eligibleUserIds = isEligible ? [userId] : new List<Guid>();
        await SyncTeamMembershipAsync(team, eligibleUserIds, cancellationToken, singleUserSync: userId);
    }

    private async Task SyncCoordinatorsMembershipForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var team = await GetSystemTeamSnapshotAsync(SystemTeamType.Coordinators, cancellationToken);
        if (team is null)
        {
            logger.LogWarning("Coordinators system team not found");
            return;
        }

        var teamsById = await teamService.GetTeamsAsync(cancellationToken);
        var isCoordinatorAnywhere = teamsById.Values
            .Where(t => t.IsActive && !t.IsSystemTeam && t.ParentTeamId is null)
            .Any(t => t.Members.Any(m => m.UserId == userId && m.Role == TeamMemberRole.Coordinator));

        var isEligible = isCoordinatorAnywhere
            && await ConsentService.HasAllRequiredConsentsForTeamAsync(userId, SystemTeamIds.Coordinators, cancellationToken);

        var eligibleUserIds = isEligible ? [userId] : new List<Guid>();
        await SyncTeamMembershipAsync(team, eligibleUserIds, cancellationToken, singleUserSync: userId);
    }

    public async Task SyncBarrioLeadsTeamAsync(SyncReport? report = null, CancellationToken cancellationToken = default)
    {
        logger.LogDebug("Syncing Barrio Leads team");
        var step = new SyncStepResult("Barrio Leads");

        var team = await GetSystemTeamSnapshotAsync(SystemTeamType.BarrioLeads, cancellationToken);
        if (team is null)
        {
            logger.LogWarning("Barrio Leads system team not found");
            report?.Steps.Add(step);
            return;
        }

        var activeLeadUserIds = await campLeadDirectory.GetActiveLeadUserIdsAsync(cancellationToken);
        var eligibleUserIds = activeLeadUserIds.ToList();

        await SyncTeamMembershipAsync(team, eligibleUserIds, cancellationToken, step: step);
        report?.Steps.Add(step);
    }

    private async Task SyncBarrioLeadsMembershipForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var team = await GetSystemTeamSnapshotAsync(SystemTeamType.BarrioLeads, cancellationToken);
        if (team is null)
        {
            logger.LogWarning("Barrio Leads system team not found");
            return;
        }

        var isLeadAnywhere = await campLeadDirectory.IsLeadAnywhereAsync(userId, cancellationToken);

        // Avoids an IX_team_members_active_unique violation when re-registering.
        if (isLeadAnywhere)
        {
            var alreadyActive = team.ActiveMemberUserIds.Contains(userId);
            if (alreadyActive)
            {
                return;
            }
        }

        var eligibleUserIds = isLeadAnywhere ? [userId] : new List<Guid>();
        await SyncTeamMembershipAsync(team, eligibleUserIds, cancellationToken, singleUserSync: userId);
    }

    private async Task<SystemTeamMembershipSnapshot?> GetSystemTeamSnapshotAsync(
        SystemTeamType teamType, CancellationToken cancellationToken) =>
        (await teamService.GetTeamsAsync(cancellationToken)).Values
            .Where(t => t.SystemTeamType == teamType)
            .Select(t => new SystemTeamMembershipSnapshot(
                t.Id, t.Name, t.Slug, t.IsHidden, t.Members.Select(m => m.UserId).ToList()))
            .FirstOrDefault();

    private async Task SyncTeamMembershipAsync(SystemTeamMembershipSnapshot team, List<Guid> eligibleUserIds,
        CancellationToken cancellationToken, Guid? singleUserSync = null, SyncStepResult? step = null)
    {
        var currentMemberIds = team.ActiveMemberUserIds.ToHashSet();

        var eligibleSet = eligibleUserIds.ToHashSet();

        // Single-user mode evaluates only that user and removes nobody else.
        var scopeIds = singleUserSync.HasValue
            ? [singleUserSync.Value]
            : currentMemberIds.Union(eligibleSet).ToHashSet();

        var toAdd = scopeIds.Where(id => eligibleSet.Contains(id) && !currentMemberIds.Contains(id)).ToList();
        var toRemove = scopeIds.Where(id => currentMemberIds.Contains(id) && !eligibleSet.Contains(id)).ToList();

        if (toAdd.Count == 0 && toRemove.Count == 0)
            return;

        var now = clock.GetCurrentInstant();

        var affectedUserIds = toAdd.Concat(toRemove);
        var usersById = await userService.GetUserInfosAsync(affectedUserIds, cancellationToken);
        var userNames = usersById.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.BurnerName);

        await teamService.ApplySystemTeamMembershipDeltaAsync(
            team.Id, toAdd, toRemove, now, cancellationToken);

        // Provisioning failures must not hide already-committed membership changes from the audit trail.
        foreach (var userId in toAdd)
        {
            var userName = userNames.GetValueOrDefault(userId, userId.ToString());
            step?.Added(userId, userName);
            await auditLogService.LogAsync(
                // A persisted audit discriminator: stays a literal.
                TeamsAuditActions.TeamMemberAdded, "Team", team.Id,
                $"{userName} added to {team.Name} by system sync",
                nameof(SystemTeamSyncJob),
                targetId: userId, targetType: AuditSubjectTypes.User);
        }

        foreach (var userId in toRemove)
        {
            var userName = userNames.GetValueOrDefault(userId, userId.ToString());
            step?.Removed(userId, userName);
            await auditLogService.LogAsync(
                TeamsAuditActions.TeamMemberRemoved, "Team", team.Id,
                $"{userName} removed from {team.Name} by system sync",
                nameof(SystemTeamSyncJob),
                targetId: userId, targetType: AuditSubjectTypes.User);
        }

        foreach (var userId in toAdd)
        {
            await googleSyncService.AddUserToTeamResourcesAsync(
                team.Id,
                userId,
                cancellationToken,
                GoogleSyncSource.SystemTeamSync);
        }

        logger.LogInformation(
            "Synced {TeamName} team: added {AddCount}, removed {RemoveCount}",
            team.Name, toAdd.Count, toRemove.Count);

        if (toAdd.Count > 0 && !team.IsHidden)
        {
            var resources = await TeamResourceService.GetTeamResourcesAsync(team.Id, cancellationToken);
            var resourceTuples = resources.Select(r => (r.Name, r.Url)).ToList();

            var addedUsersWithEmails = await userService
                .GetUserInfosAsync(toAdd, cancellationToken);

            foreach (var userId in toAdd)
            {
                if (!addedUsersWithEmails.TryGetValue(userId, out var user))
                    continue;
                if (user.IsTombstone)
                {
                    logger.LogWarning("Skipping added-to-team welcome for unavailable user {UserId} team {TeamId}", userId, team.Id);
                    continue;
                }

                try
                {
                    var email = user.Email!;
                    var language = user.PreferredLanguage;
                    await emailService.SendAsync(emailMessages.AddedToTeam(
                        user.Id,
                        email, user.BurnerName, team.Name, team.Slug,
                        resourceTuples, language.IsSupportedCultureCode() ? language : CultureCatalog.DefaultCultureCode), cancellationToken);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to send added-to-team email for user {UserId} team {TeamId}",
                        user.Id, team.Id);
                }
            }
        }
    }
}

internal sealed record SystemTeamMembershipSnapshot(
    Guid Id,
    string Name,
    string Slug,
    bool IsHidden,
    IReadOnlyList<Guid> ActiveMemberUserIds);
