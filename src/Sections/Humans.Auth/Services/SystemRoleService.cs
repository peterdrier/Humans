using System.Globalization;
using System.Resources;
using Humans.Auth.Authorization;
using Humans.Auth.Data;
using Humans.Auth.Contracts;
using NodaTime;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Base.Constants;
using Humans.Auth.Domain;
using Humans.Audit.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Notifications.Contracts;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;


namespace Humans.Auth.Services;

internal sealed class SystemRoleService(
    ISystemRoleRepository repository,
    IUserService userService,
    IAuditLogService auditLogService,
    INotificationEmitter notificationService,
    CachingSystemRoleService rowCache,
    RoleCatalog catalog,
    IClock clock,
    ILogger<SystemRoleService> logger,
    ICurrentUserContext caller,
    IEnumerable<ISectionPermissions> sections) : ISystemRoleManagement, IUserDataContributor, IUserMerge
{
    internal const string SystemRoles = "SystemRoles";

    // Audit subject of a role's permission keys; a role has no id, so the subject id is Guid.Empty.
    private const string RolePermissionSubject = "SystemRole";

    // auth_role_assignments.Notes is varchar(2000).
    internal const int MaxNotesLength = 2000;

    private static readonly ResourceManager NoticeResources = new(typeof(AuthResource));

    public async Task<(IReadOnlyList<SystemRoleSummarySnapshot> Items, int TotalCount)> GetFilteredAsync(
        string? roleFilter, bool activeOnly, int page, int pageSize, Instant now,
        CancellationToken ct = default)
    {
        var (items, totalCount) = await repository.GetFilteredAsync(
            string.IsNullOrWhiteSpace(roleFilter) ? null : catalog.StoredNames(roleFilter), activeOnly, page, pageSize, now, ct);

        return (await ToSummarySnapshotsAsync(items, ct), totalCount);
    }

    public async Task<SystemRoleDetailSnapshot?> GetByIdAsync(Guid assignmentId, CancellationToken ct = default)
    {
        var assignment = await repository.GetByIdAsync(assignmentId, ct);
        if (assignment is null) return null;

        var user = await userService.GetUserInfoAsync(assignment.UserId, ct);
        return new SystemRoleDetailSnapshot(
            assignment.UserId,
            catalog.Canonical(assignment.RoleName),
            user?.BurnerName ?? "Unknown");
    }

    public async Task<IReadOnlyList<SystemRoleSummarySnapshot>> GetByUserIdAsync(Guid userId, CancellationToken ct = default)
    {
        var items = await repository.GetByUserIdAsync(userId, ct);
        return await ToSummarySnapshotsAsync(items, ct);
    }

    private async Task<IReadOnlyList<SystemRoleSummarySnapshot>> ToSummarySnapshotsAsync(
        IReadOnlyList<SystemRole> assignments,
        CancellationToken ct)
    {
        var userIds = assignments
            .Select(a => a.UserId)
            .Distinct()
            .ToList();
        var users = userIds.Count == 0
            ? new Dictionary<Guid, UserInfo>()
            : await userService.GetUserInfosAsync(userIds, ct);

        return [.. assignments.Select(assignment =>
        {
            users.TryGetValue(assignment.UserId, out var user);
            return new SystemRoleSummarySnapshot(
            assignment.Id,
            assignment.UserId,
            user?.Email,
            catalog.Canonical(assignment.RoleName),
            assignment.ValidFrom,
            assignment.ValidTo,
            assignment.Notes,
            assignment.CreatedByUserId);
        })];
    }

    public async Task<SystemRoleResult> AssignRoleAsync(
        Guid userId, string roleName, Guid assignerId,
        string? notes,
        CancellationToken ct = default)
    {
        if (!catalog.Contains(roleName))
        {
            return new SystemRoleResult(false, "UnknownRole");
        }

        if (notes?.Length > MaxNotesLength)
        {
            return new SystemRoleResult(false, "NotesTooLong");
        }

        var assignee = await userService.GetRawUserInfoAsync(userId, ct);
        if (assignee is null || assignee.IsTombstone)
        {
            logger.LogWarning("Role {RoleName} assignment refused for unavailable user {UserId}", roleName, userId);
            return new SystemRoleResult(false, "UserUnavailable");
        }

        var now = clock.GetCurrentInstant();

        var hasOverlap = await repository.HasOverlappingAssignmentAsync(
            userId, catalog.StoredNames(roleName), now, validTo: null, ct);
        if (hasOverlap)
        {
            return new SystemRoleResult(false, "RoleAlreadyActive");
        }

        var systemRole = new SystemRole
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            RoleName = roleName,
            ValidFrom = now,
            Notes = notes,
            CreatedAt = now,
            CreatedByUserId = assignerId,
        };

        await repository.AddAsync(systemRole, ct);
        rowCache.Clear();

        await auditLogService.LogAsync(
            AuthAuditActions.RoleAssigned, AuditSubjectTypes.User, userId,
            $"'{roleName}'",
            assignerId);

        await NotifyRoleChangedAsync(userId, roleName, assigned: true);

        return new SystemRoleResult(true);
    }

    public async Task<SystemRoleResult> RevokeRoleAsync(
        Guid assignmentId, Guid revokerId,
        string? notes,
        CancellationToken ct = default)
    {
        var systemRole = await repository.FindForMutationAsync(assignmentId, ct);

        if (systemRole is null)
        {
            return new SystemRoleResult(false, "NotFound");
        }

        var now = clock.GetCurrentInstant();

        if (!systemRole.IsActive(now))
        {
            return new SystemRoleResult(false, "RoleNotActive");
        }

        var endedNotes = string.IsNullOrWhiteSpace(notes) ? systemRole.Notes
            : string.IsNullOrEmpty(systemRole.Notes) ? $"Revoked: {notes}"
            : $"{systemRole.Notes} | Revoked: {notes}";
        if (endedNotes?.Length > MaxNotesLength)
        {
            return new SystemRoleResult(false, "NotesTooLong");
        }

        systemRole.ValidTo = now;
        systemRole.Notes = endedNotes;

        await repository.UpdateAsync(systemRole, ct);
        rowCache.Clear();

        await auditLogService.LogAsync(
            AuthAuditActions.RoleRevoked, AuditSubjectTypes.User, systemRole.UserId,
            $"'{systemRole.RoleName}'",
            revokerId);

        await NotifyRoleChangedAsync(systemRole.UserId, systemRole.RoleName, assigned: false);

        return new SystemRoleResult(true);
    }

    private async Task NotifyRoleChangedAsync(Guid userId, string roleName, bool assigned)
    {
        // The role write committed; language lookup and delivery must finish independently of the request.
        var culture = CultureInfo.GetCultureInfo(CultureCatalog.DefaultCultureCode);
        try
        {
            var language = (await userService.GetUserInfoAsync(userId, CancellationToken.None))?.PreferredLanguage;
            culture = CultureInfo.GetCultureInfo(
                language.IsSupportedCultureCode() ? language! : CultureCatalog.DefaultCultureCode);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to resolve role notification language for user {UserId}; using English", userId);
        }

        try
        {
            var key = assigned ? "Auth_Notification_RoleAssigned" : "Auth_Notification_RoleRevoked";
            await notificationService.SendAsync(
                AuthNotificationSources.SystemRoleChanged,
                NotificationClass.Informational,
                NotificationPriority.Normal,
                string.Format(culture, NoticeResources.GetString(key, culture)!, roleName),
                [userId],
                actionUrl: "/Profile",
                cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to dispatch RoleAssignmentChanged notification for user {UserId} role {Role}", userId, roleName);
        }
    }

    public Task<bool> IsUserAdminAsync(Guid userId, CancellationToken cancellationToken = default) =>
        HasActiveRoleAsync(userId, RoleNames.Admin, cancellationToken);

    public Task<bool> IsUserBoardMemberAsync(Guid userId, CancellationToken cancellationToken = default) =>
        HasActiveRoleAsync(userId, RoleNames.Board, cancellationToken);

    public Task<bool> IsUserTeamsAdminAsync(Guid userId, CancellationToken cancellationToken = default) =>
        HasActiveRoleAsync(userId, TeamsRoles.TeamsAdmin, cancellationToken);

    public Task<bool> HasActiveRoleAsync(Guid userId, string roleName, CancellationToken cancellationToken = default) =>
        repository.HasActiveRoleAsync(userId, catalog.StoredNames(roleName), clock.GetCurrentInstant(), cancellationToken);

    public Task<bool> HasAnyActiveAssignmentAsync(Guid userId, CancellationToken cancellationToken = default) =>
        repository.HasAnyActiveAssignmentAsync(userId, clock.GetCurrentInstant(), cancellationToken);

    public Task<IReadOnlyList<Guid>> GetUserIdsWithActiveAssignmentsAsync(CancellationToken cancellationToken = default) =>
        repository.GetUserIdsWithActiveAssignmentsAsync(clock.GetCurrentInstant(), cancellationToken);

    public Task<IReadOnlyList<Guid>> GetActiveUserIdsInRoleAsync(
        string roleName, CancellationToken ct = default) =>
        repository.GetActiveUserIdsInRoleAsync(catalog.StoredNames(roleName), clock.GetCurrentInstant(), ct);

    public async Task<int> RevokeAllActiveAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();

        var activeRoles = await repository.GetActiveForUserForMutationAsync(userId, now, ct);

        if (activeRoles.Count == 0)
            return 0;

        foreach (var role in activeRoles)
        {
            role.ValidTo = now;
        }

        await repository.UpdateManyAsync(activeRoles, ct);
        rowCache.Clear();

        return activeRoles.Count;
    }

    public async Task ReassignAsync(Guid sourceUserId, Guid targetUserId, Guid actorUserId, Instant updatedAt,
        CancellationToken cancellationToken)
    {
        // The merge commits each section's step on its own, so the re-FK is final when it returns. Evict even
        // when it throws.
        try
        {
            await repository.ReassignToUserAsync(sourceUserId, targetUserId, updatedAt, catalog.Canonical, cancellationToken);
        }
        finally
        {
            rowCache.Clear();
        }
    }

    public async Task<IReadOnlyList<SystemRoleSnapshot>> GetActiveForUserAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        var all = await repository.GetByUserIdAsync(userId, ct);
        return [.. all
            .Where(ra => ra.IsActive(now))
            .Select(ra => new SystemRoleSnapshot(catalog.Canonical(ra.RoleName), ra.ValidTo))];
    }

    public async Task<IReadOnlyDictionary<string, int>> GetActiveCountsByRoleAsync(CancellationToken ct = default)
    {
        var stored = await repository.GetActiveCountsByRoleAsync(clock.GetCurrentInstant(), ct);
        return stored
            .GroupBy(entry => catalog.Canonical(entry.Key), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Value), StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<SystemRolePermissionRow>> GetRolePermissionsAsync(CancellationToken ct = default) =>
        [.. (await repository.GetRolePermissionsAsync(ct)).Select(p => new SystemRolePermissionRow(p.Id, catalog.Canonical(p.RoleName), p.PermissionKey))];

    public async Task<bool> SetRolePermissionsAsync(
        string roleName, IReadOnlyCollection<string> permissionKeys, CancellationToken ct = default)
    {
        var actorUserId = await RequireAdminAsync(ct);
        if (!catalog.Contains(roleName) || !SystemRoleRules.CarriesPermissionKeys(roleName))
            return false;

        var held = (await GetRolePermissionsAsync(ct))
            .Where(p => string.Equals(p.RoleName, roleName, StringComparison.Ordinal))
            .ToList();
        var wanted = permissionKeys.ToHashSet(StringComparer.Ordinal);
        var added = wanted
            .Where(key => !held.Any(p => string.Equals(p.PermissionKey, key, StringComparison.Ordinal)))
            .Select(key => new SystemRolePermission { Id = Guid.NewGuid(), RoleName = roleName, PermissionKey = key })
            .ToList();
        // A stored key no section declares would go live, unreviewed, the day a key of that name ships.
        var declared = sections.SelectMany(s => s.Permissions).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        if (added.Any(p => !declared.Contains(p.PermissionKey)))
            return false;

        var removed = held.Where(p => !wanted.Contains(p.PermissionKey)).ToList();
        if (added.Count == 0 && removed.Count == 0)
            return true;

        await repository.UpdateRolePermissionsAsync(added, [.. removed.Select(p => p.Id)], ct);

        foreach (var key in added.Select(p => p.PermissionKey))
            await LogRolePermissionAsync(AuthAuditActions.RolePermissionAdded, $"'{key}' added to system role '{roleName}'", actorUserId);

        foreach (var key in removed.Select(p => p.PermissionKey))
            await LogRolePermissionAsync(AuthAuditActions.RolePermissionRemoved, $"'{key}' removed from system role '{roleName}'", actorUserId);

        return true;
    }

    /// <summary>
    /// Never itself a permission: whoever could tick role keys could grant themselves anything. A person must be Admin
    /// (checked on the survivor of a merged-away cookie); a system caller may, and is null here.
    /// </summary>
    private async Task<Guid?> RequireAdminAsync(CancellationToken ct)
    {
        if (caller.SystemName is not null)
            return null;

        var userId = caller.RequireUserId();
        userId = (await userService.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        if (!await IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin edits the permission keys a system role carries.");
        return userId;
    }

    private Task LogRolePermissionAsync(AuditActionDefinition action, string description, Guid? actorUserId) =>
        actorUserId is { } userId
            ? auditLogService.LogAsync(action, RolePermissionSubject, Guid.Empty, description, userId)
            : auditLogService.LogAsync(action, RolePermissionSubject, Guid.Empty, description, caller.SystemName!);

    /// <summary>Rows the <c>auth.role-renames</c> backfill still has to rewrite.</summary>
    internal async Task<IReadOnlyList<(Guid UserId, string StoredName, string CurrentName, Instant? ValidTo)>>
        GetRowsUnderFormerNamesAsync(CancellationToken ct)
    {
        var rows = await repository.GetByRoleNamesForMutationAsync(catalog.AllFormerNames, ct);
        return [.. rows.Select(r => (r.UserId, r.RoleName, catalog.Canonical(r.RoleName), r.ValidTo))];
    }

    /// <summary>Idempotent: a second run finds no row under a former name.</summary>
    internal async Task<int> RewriteFormerNamesAsync(CancellationToken ct)
    {
        var rows = await repository.GetByRoleNamesForMutationAsync(catalog.AllFormerNames, ct);
        foreach (var row in rows)
        {
            row.RoleName = catalog.Canonical(row.RoleName);
        }

        await repository.UpdateManyAsync(rows, ct);
        rowCache.Clear();
        return rows.Count;
    }

    /// <summary>Active rows the <c>auth.end-retired-roles</c> backfill still has to end.</summary>
    internal async Task<IReadOnlyList<SystemRole>> GetActiveRowsUnderRetiredNamesAsync(CancellationToken ct)
    {
        var now = clock.GetCurrentInstant();
        var retired = (await repository.GetActiveCountsByRoleAsync(now, ct)).Keys
            .Where(name => !catalog.Contains(catalog.Canonical(name)))
            .ToList();
        return [.. (await repository.GetByRoleNamesForMutationAsync(retired, ct)).Where(r => r.IsActive(now))];
    }

    /// <summary>
    /// Ends every active row under a name no section declares any more, auditing each as revoked by
    /// <paramref name="actorUserId"/>. Idempotent: a second run finds nothing active.
    /// </summary>
    internal async Task<int> EndRetiredRolesAsync(Guid actorUserId, CancellationToken ct)
    {
        var rows = await GetActiveRowsUnderRetiredNamesAsync(ct);
        var now = clock.GetCurrentInstant();
        foreach (var row in rows)
            row.ValidTo = now;

        await repository.UpdateManyAsync(rows, ct);
        rowCache.Clear();

        foreach (var row in rows)
        {
            await auditLogService.LogAsync(
                AuthAuditActions.RoleRevoked, AuditSubjectTypes.User, row.UserId,
                $"'{row.RoleName}' (retired role)", actorUserId);
        }
        return rows.Count;
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        var assignments = await repository.GetByUserIdAsync(userId, ct);

        var shaped = assignments.Select(ra => new
        {
            RoleName = catalog.Canonical(ra.RoleName),
            ValidFrom = ra.ValidFrom.ToIso8601(),
            ValidTo = ra.ValidTo.ToIso8601(),
        }).ToList();

        return [new UserDataSlice(SystemRoles, shaped)];
    }

    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [SystemRoles] =
                "Partially retained: expired role rows (role name + validity dates, keyed to the " +
                "user id the Users section tombstones) stay as the association's record of who " +
                "held which governance office — Ley Orgánica 1/2002 Arts. 11 and 14, GDPR " +
                "Art. 17(3)(b). Every still-active assignment is ended immediately.",
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        RevokeAllActiveAsync(userId, ct);
}
