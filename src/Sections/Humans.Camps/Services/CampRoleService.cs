using System.Globalization;
using System.Resources;
using Humans.Google.Contracts;
using Humans.Audit.Contracts;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Options;
using NodaTime;

namespace Humans.Camps.Services;

internal sealed class CampRoleService(
    ICampRepository repo,
    ICampRoleCampAccess campAccess,
    CampCaller caller,
    IUserService userService,
    IAuditLogService auditLog,
    INotificationEmitter notificationEmitter,
    IOptions<GoogleWorkspaceOptions> googleOptions,
    IClock clock,
    ILogger<CampRoleService> logger) : ICampRoleService, ICampRoleAssignment, ICampRoleSeeding, IGoogleGroupMembershipSource
{
    private static readonly ResourceManager NoticeResources = new(typeof(CampsResource));

    public async Task<CampAdminMutationResult> CreateDefinitionAsync(CampRoleDefinitionInput input, CancellationToken ct = default) =>
        await CreateDefinitionCoreAsync(input, await caller.RequireCampsAdminAsync(ct), ct);

    private async Task<CampAdminMutationResult> CreateDefinitionCoreAsync(CampRoleDefinitionInput input, Guid actorUserId, CancellationToken ct)
    {
        if (ValidateDefinitionInput(input.SlotCount, input.MinimumRequired, input.Slug) is { } error)
            return new(false, error);
        var slug = input.Slug.Trim().ToLowerInvariant();

        if (await repo.DefinitionNameExistsAsync(input.Name, excludingId: null, ct))
            return new(false, $"A camp role definition named '{input.Name}' already exists.");

        if (await repo.DefinitionSlugExistsAsync(slug, excludingId: null, ct))
            return new(false, $"A camp role definition with slug '{slug}' already exists.");

        var now = clock.GetCurrentInstant();
        var def = new CampRoleDefinition
        {
            Id = Guid.NewGuid(),
            CreatedAt = now,
            UpdatedAt = now,
        };

        ApplyDefinitionFields(def, input, slug);

        await repo.AddDefinitionAsync(def, ct); // SaveChangesAsync first
        await auditLog.LogAsync(
            CampsAuditActions.CampRoleDefinitionCreated,
            nameof(CampRoleDefinition),
            def.Id,
            $"Created camp role definition '{def.Name}'.",
            actorUserId);

        return new(true);
    }

    private static void ApplyDefinitionFields(CampRoleDefinition definition, CampRoleDefinitionInput input, string slug)
    {
        definition.Name = input.Name;
        definition.Slug = slug;
        definition.Description = input.Description;
        definition.SlotCount = input.SlotCount;
        definition.MinimumRequired = input.MinimumRequired;
        definition.SortOrder = input.SortOrder;
    }

    private static string? ValidateDefinitionInput(int slotCount, int minimumRequired, string slug)
    {
        if (minimumRequired < 0 || minimumRequired > slotCount)
            return $"MinimumRequired must satisfy 0 ≤ MinimumRequired ≤ SlotCount (got SlotCount={slotCount}, MinimumRequired={minimumRequired}).";
        if (string.IsNullOrWhiteSpace(slug))
            return "Slug is required.";
        var normalized = slug.Trim().ToLowerInvariant();
        if (!SlugHelper.IsValidKebabSlug(normalized))
            return "Slug must be kebab-case (lowercase letters, digits, and hyphens; no leading, trailing, or consecutive hyphens; max 60 chars).";
        // "create" would route to CampAdminController.CreateRole instead of RolesDrillDown.
        return string.Equals(normalized, "create", StringComparison.Ordinal)
            ? "\"create\" is reserved and cannot be used as a camp role slug." : null;
    }

    public async Task<UpdateCampRoleDefinitionResult> UpdateDefinitionAsync(Guid id, CampRoleDefinitionInput input, CancellationToken ct = default)
    {
        var actorUserId = await caller.RequireCampsAdminAsync(ct);
        if (ValidateDefinitionInput(input.SlotCount, input.MinimumRequired, input.Slug) is { } error)
            return UpdateCampRoleDefinitionResult.Rejected(error);
        var slug = input.Slug.Trim().ToLowerInvariant();

        var existing = await repo.GetDefinitionByIdAsync(id, ct);
        if (existing is null) return UpdateCampRoleDefinitionResult.NotFound;

        // Special role definitions (Camp Lead, Workshop Lead) are immutable except
        // for SlotCount + Description.
        if (existing.SpecialRole != CampSpecialRole.None)
        {
            if (!string.Equals(existing.Name, input.Name, StringComparison.Ordinal)
                || !string.Equals(existing.Slug, slug, StringComparison.Ordinal)
                || existing.SortOrder != input.SortOrder
                || existing.MinimumRequired != input.MinimumRequired)
            {
                return UpdateCampRoleDefinitionResult.Rejected(
                    $"Camp role '{existing.Name}' is a system role; only SlotCount and Description can be changed.");
            }
        }

        if (await repo.DefinitionNameExistsAsync(input.Name, excludingId: id, ct))
            return UpdateCampRoleDefinitionResult.Rejected($"A camp role definition named '{input.Name}' already exists.");

        if (await repo.DefinitionSlugExistsAsync(slug, excludingId: id, ct))
            return UpdateCampRoleDefinitionResult.Rejected($"A camp role definition with slug '{slug}' already exists.");

        var now = clock.GetCurrentInstant();
        var updated = await repo.UpdateDefinitionAsync(id, def =>
        {
            ApplyDefinitionFields(def, input, slug);
            def.UpdatedAt = now;
        }, ct);

        if (!updated) return UpdateCampRoleDefinitionResult.NotFound;

        await auditLog.LogAsync(
            CampsAuditActions.CampRoleDefinitionUpdated,
            nameof(CampRoleDefinition),
            id,
            $"Updated camp role definition '{input.Name}'.",
            actorUserId);

        return UpdateCampRoleDefinitionResult.Updated(input.Name);
    }

    public async Task<bool> DeactivateDefinitionAsync(Guid id, CancellationToken ct = default)
    {
        var actorUserId = await caller.RequireCampsAdminAsync(ct);
        var existing = await repo.GetDefinitionByIdAsync(id, ct);
        if (existing is null) return false;
        if (existing.SpecialRole != CampSpecialRole.None)
        {
            throw new InvalidOperationException(
                $"Camp role '{existing.Name}' is a system role and cannot be deactivated.");
        }

        var now = clock.GetCurrentInstant();
        var updated = await repo.UpdateDefinitionAsync(id, def =>
        {
            if (def.DeactivatedAt is null)
                def.DeactivatedAt = now;
            def.UpdatedAt = now;
        }, ct);
        if (!updated) return false;

        await auditLog.LogAsync(
            CampsAuditActions.CampRoleDefinitionDeactivated,
            nameof(CampRoleDefinition), id,
            "Deactivated camp role definition.", actorUserId);
        return true;
    }

    public async Task<bool> ReactivateDefinitionAsync(Guid id, CancellationToken ct = default)
    {
        var actorUserId = await caller.RequireCampsAdminAsync(ct);
        var now = clock.GetCurrentInstant();
        var updated = await repo.UpdateDefinitionAsync(id, def =>
        {
            def.DeactivatedAt = null;
            def.UpdatedAt = now;
        }, ct);
        if (!updated) return false;

        await auditLog.LogAsync(
            CampsAuditActions.CampRoleDefinitionReactivated,
            nameof(CampRoleDefinition), id,
            "Reactivated camp role definition.", actorUserId);
        return true;
    }

    public async Task<AssignCampRoleOutcome> AssignAsync(
        Guid campSeasonId, Guid roleDefinitionId, Guid campMemberId, CancellationToken ct = default,
        Guid? addUserId = null) =>
        await AssignCoreAsync(
            campSeasonId, roleDefinitionId, campMemberId, await caller.RequireSeasonManagerAsync(campSeasonId, ct), ct, addUserId);

    Task<AssignCampRoleOutcome> ICampRoleAssignment.AssignAsync(
        Guid campSeasonId, Guid roleDefinitionId, Guid campMemberId, Guid actorUserId, CancellationToken ct, Guid? addUserId) =>
        AssignCoreAsync(campSeasonId, roleDefinitionId, campMemberId, actorUserId, ct, addUserId);

    private async Task<AssignCampRoleOutcome> AssignCoreAsync(
        Guid campSeasonId, Guid roleDefinitionId, Guid campMemberId, Guid actorUserId, CancellationToken ct = default,
        Guid? addUserId = null)
    {
        var def = await repo.GetDefinitionByIdAsync(roleDefinitionId, ct);
        if (def is null) return AssignCampRoleOutcome.RoleNotFound;
        if (def.DeactivatedAt is not null) return AssignCampRoleOutcome.RoleDeactivated;

        CampMemberLookup? memberLookup;
        if (addUserId is { } requestedUserId)
        {
            var user = await userService.GetUserInfoAsync(requestedUserId, ct);
            if (user is null) return AssignCampRoleOutcome.MemberNotFound;
            addUserId = user.Id;
            var member = (await repo.GetAllMembershipsForUserAsync(user.Id, ct))
                .FirstOrDefault(m => m.CampSeasonId == campSeasonId && m.Status != CampMemberStatus.Removed);
            campMemberId = member?.Id ?? Guid.Empty;
            memberLookup = new CampMemberLookup(campSeasonId, user.Id, CampMemberStatus.Active);
        }
        else
        {
            memberLookup = await campAccess.GetCampMemberStatusAsync(campMemberId, ct);
            if (memberLookup is null) return AssignCampRoleOutcome.MemberNotFound;
            if (memberLookup.CampSeasonId != campSeasonId) return AssignCampRoleOutcome.MemberSeasonMismatch;
            if (memberLookup.Status != CampMemberStatus.Active) return AssignCampRoleOutcome.MemberNotActive;
        }

        if (campMemberId != Guid.Empty && await repo.AssignmentExistsAsync(campSeasonId, roleDefinitionId, campMemberId, ct))
            return AssignCampRoleOutcome.AlreadyHoldsRole;

        var existingCount = await repo.CountRoleAssignmentsAsync(campSeasonId, roleDefinitionId, ct);
        if (existingCount >= def.SlotCount)
            return AssignCampRoleOutcome.SlotCapReached;

        var now = clock.GetCurrentInstant();
        var assignment = new CampRoleAssignment
        {
            Id = Guid.NewGuid(),
            CampSeasonId = campSeasonId,
            CampRoleDefinitionId = roleDefinitionId,
            CampMemberId = campMemberId,
            AssignedAt = now,
            AssignedByUserId = actorUserId,
        };

        var (inserted, membership) = await repo.AddAssignmentAsync(assignment, ct, addUserId);
        if (!inserted)
        {
            // Repo translated the unique-index race.
            return AssignCampRoleOutcome.AlreadyHoldsRole;
        }

        campMemberId = membership?.MemberId ?? campMemberId;
        if (membership is { Outcome: CampMemberInsertOutcome.Created })
        {
            await auditLog.LogAsync(
                CampsAuditActions.CampMemberAddedByLead, nameof(CampMember), campMemberId,
                "Lead added human as active camp member.", actorUserId,
                targetId: memberLookup.UserId, targetType: AuditSubjectTypes.User);
        }

        await auditLog.LogAsync(
            CampsAuditActions.CampRoleAssigned,
            nameof(CampRoleAssignment),
            assignment.Id,
            $"Assigned role '{def.Name}' to member.",
            actorUserId,
            targetId: campMemberId, targetType: nameof(CampMember));

        // Assignment is committed; request cancellation must not skip its notification.
        try
        {
            var recipientId = memberLookup.UserId;
            var culture = CultureInfo.GetCultureInfo("en");
            try
            {
                var person = await userService.GetUserInfoAsync(memberLookup.UserId, CancellationToken.None);
                recipientId = person?.Id ?? memberLookup.UserId;
                var language = person?.PreferredLanguage;
                culture = CultureInfo.GetCultureInfo(language.IsSupportedCultureCode() ? language! : "en");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to resolve role notification language for user {UserId}; using English", memberLookup.UserId);
            }

            await notificationEmitter.SendAsync(
                source: CampsNotificationSources.CampRoleAssigned,
                notificationClass: NotificationClass.Informational,
                priority: NotificationPriority.Normal,
                title: string.Format(culture, NoticeResources.GetString("Camps_Notification_RoleAssigned", culture)!, def.Name),
                recipientUserIds: [recipientId],
                cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Notification failed for CampRoleAssigned (assignment {AssignmentId}).", assignment.Id);
        }

        return AssignCampRoleOutcome.Assigned;
    }

    public async Task<bool> UnassignAsync(Guid assignmentId, CancellationToken ct = default)
    {
        var assignment = await repo.GetAssignmentByIdAsync(assignmentId, ct);
        if (assignment is null) return false;
        var actorUserId = await caller.RequireSeasonManagerAsync(assignment.CampSeasonId, ct);

        var deleted = await repo.DeleteAssignmentAsync(assignmentId, ct);
        if (!deleted) return false;

        await auditLog.LogAsync(
            CampsAuditActions.CampRoleUnassigned,
            nameof(CampRoleAssignment),
            assignmentId,
            "Unassigned camp role.",
            actorUserId,
            targetId: assignment.CampMemberId,
            targetType: nameof(CampMember));

        return true;
    }

    public async Task<int> SeedSystemRolesAsync(CancellationToken ct = default) =>
        await SeedSystemRolesCoreAsync(await caller.RequireCampsAdminAsync(ct), ct);

    private async Task<int> SeedSystemRolesCoreAsync(Guid actorUserId, CancellationToken ct)
    {
        var now = clock.GetCurrentInstant();

        // Idempotent seed across every non-None CampSpecialRole value. The
        // enum is the source of truth — adding a new value automatically picks
        // it up on the next seed-button click.
        var definitionsCreated = 0;
        foreach (var specialRole in Enum.GetValues<CampSpecialRole>())
        {
            if (specialRole == CampSpecialRole.None) continue;
            var (name, slug, sortOrder, slotCount, minimumRequired, description) = specialRole switch
            {
                CampSpecialRole.Lead => (
                    CampSystemRoles.CampLeadName,
                    CampSystemRoles.CampLeadSlug,
                    CampSystemRoles.CampLeadSortOrder,
                    CampSystemRoles.CampLeadSlotCount,
                    CampSystemRoles.CampLeadMinimumRequired,
                    "Authorizes camp-management actions (Edit, members, roles, leads) and camp-event submission. Sort-to-top of the camp's Roles panel."),
                CampSpecialRole.Workshop => (
                    CampSystemRoles.WorkshopLeadName,
                    CampSystemRoles.WorkshopLeadSlug,
                    CampSystemRoles.WorkshopLeadSortOrder,
                    CampSystemRoles.WorkshopLeadSlotCount,
                    CampSystemRoles.WorkshopLeadMinimumRequired,
                    "Authorizes camp-event submission alongside Camp Lead. Does not grant general camp-management authority."),
                _ => throw new InvalidOperationException($"No seed defaults for special role '{specialRole}'."),
            };

            if (await repo.GetSpecialDefinitionAsync(specialRole, ct) is null)
            {
                var definition = new CampRoleDefinition
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    Slug = slug,
                    Description = description,
                    SlotCount = slotCount,
                    MinimumRequired = minimumRequired,
                    SortOrder = sortOrder,
                    SpecialRole = specialRole,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                await repo.AddDefinitionAsync(definition, ct);
                await auditLog.LogAsync(
                    CampsAuditActions.CampRoleDefinitionCreated,
                    nameof(CampRoleDefinition),
                    definition.Id,
                    $"Seeded system camp role '{name}'.",
                    actorUserId);
                definitionsCreated++;
            }
        }

        return definitionsCreated;
    }

    // Leaf carve: the camp-role verbs the dev seeders drive (see ICampRoleSeeding).

    /// <inheritdoc />
    async Task<IReadOnlyList<CampRoleDefinitionSeedInfo>> ICampRoleSeeding.ListDefinitionsForSeedAsync(
        bool includeDeactivated, CancellationToken cancellationToken)
    {
        var definitions = await ListDefinitionsAsync(includeDeactivated, cancellationToken);
        return definitions.Select(d => new CampRoleDefinitionSeedInfo(d.Name)).ToList();
    }

    /// <inheritdoc />
    async Task ICampRoleSeeding.CreateDefinitionForSeedAsync(
        string name, string slug, string? description, int slotCount, int minimumRequired,
        int sortOrder, Guid actorUserId, CancellationToken cancellationToken)
    {
        var result = await CreateDefinitionCoreAsync(
            new CampRoleDefinitionInput(name, slug, description, slotCount, minimumRequired, sortOrder),
            actorUserId, cancellationToken);
        if (!result.Succeeded) throw new InvalidOperationException(result.ErrorMessage);
    }

    /// <inheritdoc />
    Task<int> ICampRoleSeeding.SeedSystemRolesAsync(Guid actorUserId, CancellationToken cancellationToken) =>
        SeedSystemRolesCoreAsync(actorUserId, cancellationToken);

    /// <inheritdoc />
    async Task<Guid?> ICampRoleSeeding.GetDefinitionIdBySlugAsync(string slug, CancellationToken cancellationToken) =>
        (await GetDefinitionBySlugAsync(slug, cancellationToken))?.Id;

    public async Task<IReadOnlyList<CampRoleDefinitionInfo>> ListDefinitionsAsync(bool includeDeactivated, CancellationToken ct = default)
    {
        var definitions = await repo.ListDefinitionsAsync(includeDeactivated, ct);
        return definitions.Select(CreateCampRoleDefinitionInfo).ToList();
    }

    public async Task<CampRoleDefinitionInfo?> GetDefinitionByIdAsync(Guid id, CancellationToken ct = default)
    {
        var definition = await repo.GetDefinitionByIdAsync(id, ct);
        return definition is null ? null : CreateCampRoleDefinitionInfo(definition);
    }

    public async Task<CampRoleDefinitionInfo?> GetDefinitionBySlugAsync(string slug, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var definition = await repo.GetDefinitionBySlugAsync(slug.Trim(), ct);
        return definition is null ? null : CreateCampRoleDefinitionInfo(definition);
    }

    private static CampRoleDefinitionInfo CreateCampRoleDefinitionInfo(CampRoleDefinition definition) =>
        new(
            definition.Id,
            definition.Name,
            definition.Slug,
            definition.Description,
            definition.SlotCount,
            definition.MinimumRequired,
            definition.SortOrder,
            definition.DeactivatedAt);

    public async Task<CampRolesPanelData> BuildPanelAsync(Guid campSeasonId, CancellationToken ct = default)
    {
        var definitions = await repo.ListDefinitionsAsync(includeDeactivated: false, ct);
        var assignments = await repo.GetAssignmentsForSeasonAsync(campSeasonId, ct);

        var rows = definitions.Select(def =>
        {
            var defAssignments = assignments
                .Where(a => a.CampRoleDefinitionId == def.Id)
                .ToList();

            var filled = defAssignments.Select(a =>
                new CampRolesPanelSlot(a.Id, a.CampMember.UserId)
                { AssignedAt = a.AssignedAt }).ToList();

            var current = filled.Count;
            var empty = Math.Max(0, def.SlotCount - current);
            var overCapacity = current > def.SlotCount;

            return new CampRolesPanelRow(def, filled, empty, overCapacity, current);
        }).ToList();

        return new CampRolesPanelData(rows);
    }

    public async Task<CampRoleAssignmentInfo?> GetAssignmentByIdAsync(Guid assignmentId, CancellationToken ct = default)
    {
        var assignment = await repo.GetAssignmentByIdAsync(assignmentId, ct);
        return assignment is null
            ? null
            : new CampRoleAssignmentInfo(
                assignment.CampSeasonId);
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<CampDirectoryRoleSummary>>>
        GetDirectoryRoleSummariesAsync(Guid eventSettingsId, CancellationToken ct = default)
    {
        var definitions = await repo.ListDefinitionsAsync(includeDeactivated: false, ct);
        var targetEvent = await FindEventAsync(eventSettingsId, ct);
        if (!definitions.Any() || targetEvent is null)
            return new Dictionary<Guid, IReadOnlyList<CampDirectoryRoleSummary>>();

        // Same shape as BuildComplianceMatrixAsync but over all active definitions,
        // with SlotCount as the denominator. Counts cover the event's year; only its seasons are read.
        var seasons = await campAccess.GetCampSeasonsForComplianceAsync(eventSettingsId, ct);
        var counts = await repo.GetAssignmentCountsForYearAsync(targetEvent.Year, ct);
        var countLookup = counts.ToLookup(c => c.CampSeasonId);

        return seasons.ToDictionary(
            season => season.CampSeasonId,
            season => (IReadOnlyList<CampDirectoryRoleSummary>)definitions
                .Select(def => new CampDirectoryRoleSummary(
                    def.Name,
                    countLookup[season.CampSeasonId].FirstOrDefault(r => r.DefinitionId == def.Id).Count,
                    def.SlotCount)
                { SortOrder = def.SortOrder })
                .ToList());
    }

    public async Task<CampComplianceMatrixData?> BuildComplianceMatrixAsync(Guid eventSettingsId, CancellationToken ct = default)
    {
        var targetEvent = await FindEventAsync(eventSettingsId, ct);
        if (targetEvent is null) return null;

        var definitions = (await repo.ListDefinitionsAsync(includeDeactivated: false, ct))
            .Select(CreateCampRoleDefinitionInfo)
            .ToList();

        var seasons = await campAccess.GetCampSeasonsForComplianceAsync(eventSettingsId, ct);
        // Already filtered to active definitions and Active camp members; joins by
        // CampRoleDefinitionId so definition renames cannot empty the matrix.
        var assignments = await repo.GetActiveAssignmentsForYearsAsync([targetEvent.Year], ct);
        var assigneesBySeasonAndDefinition = assignments
            .GroupBy(a => (a.CampSeasonId, a.CampRoleDefinitionId))
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<Guid>)g.Select(a => a.CampMember.UserId).Distinct().ToList());

        var rows = seasons
            .Where(s => s.Status is CampSeasonStatus.Active or CampSeasonStatus.Full)
            .Select(s => new CampComplianceMatrixRow(
                s.CampName,
                s.CampSlug,
                s.JoinedMemberCount ?? 0,
                s.TargetMemberCount,
                definitions
                    .Select(def => assigneesBySeasonAndDefinition
                        .GetValueOrDefault((s.CampSeasonId, def.Id), []))
                    .ToList()))
            .ToList();

        return new CampComplianceMatrixData(targetEvent, definitions, rows);
    }

    private async Task<CampEventRegistration?> FindEventAsync(Guid eventSettingsId, CancellationToken ct) =>
        (await campAccess.GetSettingsAsync(ct)).Events.FirstOrDefault(e => e.EventSettingsId == eventSettingsId);

    public async Task<IReadOnlyList<CampSpecialRole>> GetMissingSpecialRolesAsync(CancellationToken ct = default)
    {
        var existing = await repo.GetExistingSpecialRolesAsync(ct);
        var existingSet = new HashSet<CampSpecialRole>(existing);
        return Enum.GetValues<CampSpecialRole>()
            .Where(r => r != CampSpecialRole.None && !existingSet.Contains(r))
            .ToList();
    }

    public async Task<CampRoleDrillDownData?> BuildDrillDownAsync(Guid roleDefinitionId, Guid eventSettingsId, CancellationToken ct = default)
    {
        var def = await repo.GetDefinitionByIdAsync(roleDefinitionId, ct);
        var targetEvent = await FindEventAsync(eventSettingsId, ct);
        if (def is null || targetEvent is null) return null;

        var seasons = await campAccess.GetCampSeasonsForComplianceAsync(eventSettingsId, ct);
        var seasonIds = seasons.Select(s => s.CampSeasonId).ToHashSet();
        var assignments = (await repo.GetAssignmentsForDefinitionInYearAsync(def.Id, targetEvent.Year, ct))
            .Where(a => seasonIds.Contains(a.CampSeasonId))
            .ToList();

        var assignmentsBySeason = assignments
            .GroupBy(a => a.CampSeasonId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rows = seasons
            .Select(s =>
            {
                var assignees = assignmentsBySeason.TryGetValue(s.CampSeasonId, out var list)
                    ? list.Select(a => new CampRoleDrillDownAssignee(a.CampMember.UserId, a.AssignedAt)).ToList()
                    : new List<CampRoleDrillDownAssignee>();

                return new CampRoleDrillDownCampRow(
                    s.CampName, s.CampSlug, assignees);
            })
            .ToList();

        var info = CreateCampRoleDefinitionInfo(def);
        // Empty Slug => no Google Group (admin hasn't assigned a slug yet).
        var groupEmail = string.IsNullOrWhiteSpace(info.Slug)
            ? null
            : BuildGroupKey(targetEvent.Year, info.Slug);
        return new CampRoleDrillDownData(info, targetEvent, groupEmail, rows);
    }

    public async Task<Dictionary<string, Guid[]>> GetExpectedAsync(
        string? groupKey = null,
        CancellationToken ct = default)
    {
        var requestedKey = string.IsNullOrWhiteSpace(groupKey) ? null : groupKey.Trim();

        // In-scope years: the public year + every open season year. This matches
        // the years users can currently interact with via the UI.
        var settings = await campAccess.GetSettingsAsync(ct);
        var inScopeYears = new HashSet<int>(settings.OpenSeasons) { settings.PublicYear };

        // Empty Slug => the definition does not get a Google Group and is not
        // listed in expected claims. Admins set the slug via the role-edit form
        // when they want a group for this role.
        var activeDefs = (await repo.ListDefinitionsAsync(includeDeactivated: false, ct))
            .Where(d => !string.IsNullOrWhiteSpace(d.Slug))
            .ToList();
        if (activeDefs.Count == 0)
            return new Dictionary<string, Guid[]>(StringComparer.OrdinalIgnoreCase);

        // GetActiveAssignmentsForYearsAsync already excludes deactivated definitions.
        var assignments = await repo.GetActiveAssignmentsForYearsAsync(inScopeYears, ct);
        var assignmentsBySlugAndYear = assignments
            .Where(a => !string.IsNullOrWhiteSpace(a.Definition.Slug))
            .GroupBy(a => (a.Definition.Slug, a.CampSeason.Year))
            .ToDictionary(
                g => g.Key,
                g => g.Select(a => a.CampMember.UserId).Distinct().ToArray());

        // Feeds the lead-fallback below.
        var assignmentsByCampSlugYear = assignments
            .Where(a => !string.IsNullOrWhiteSpace(a.Definition.Slug))
            .GroupBy(a => (a.CampSeason.CampId, a.Definition.Slug, a.CampSeason.Year))
            .ToDictionary(g => g.Key, g => g.Select(a => a.CampMember.UserId).Distinct().ToArray());

        var leadsByCampAndYear = assignments
            .Where(a => a.Definition.SpecialRole == CampSpecialRole.Lead)
            .GroupBy(a => (a.CampSeason.CampId, a.CampSeason.Year))
            .ToDictionary(g => g.Key, g => g.Select(a => a.CampMember.UserId).Distinct().ToArray());

        var result = new Dictionary<string, Guid[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in activeDefs)
        {
            foreach (var year in inScopeYears)
            {
                var key = BuildGroupKey(year, def.Slug);
                if (requestedKey is not null
                    && !string.Equals(key, requestedKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var directIds = assignmentsBySlugAndYear.TryGetValue((def.Slug, year), out var ids)
                    ? ids
                    : [];

                // For non-Lead roles: any camp that has a lead but no direct
                // assignee for this role contributes its lead(s) as a stand-in.
                Guid[] fallbackIds = [];
                if (def.SpecialRole != CampSpecialRole.Lead)
                {
                    fallbackIds = leadsByCampAndYear.Keys
                        .Where(k => k.Year == year
                            && !assignmentsByCampSlugYear.ContainsKey((k.CampId, def.Slug, year)))
                        .SelectMany(k => leadsByCampAndYear[k])
                        .Distinct()
                        .ToArray();
                }

                result[key] = directIds.Concat(fallbackIds).Distinct().ToArray();
            }
        }

        return result;
    }

    public string BuildGroupKey(int year, string slug) =>
        $"barrios-{year}-{slug}@{googleOptions.Value.Domain}";
}
