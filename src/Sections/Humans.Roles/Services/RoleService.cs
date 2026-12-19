using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Extensions;
using Humans.Base.Helpers;
using Humans.Base.Interfaces;
using Humans.Gdpr.Contracts;
using Humans.Google.Contracts;
using Humans.Permissions.Contracts;
using Humans.Roles.Contracts;
using Humans.Roles.Data;
using Humans.Roles.Domain;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;
using NodaTime;
using System.Text.RegularExpressions;

namespace Humans.Roles.Services;

/// <summary>
/// Role rules. Every write is audited here. Owner sections are asked through <see cref="IRoleOwner"/> before an
/// assign; owner trees come from <see cref="IOwnerKind"/>. Never injects the permission service (see the DI rule on
/// <see cref="IOwnerKind"/>): permission keys are checked against the sections' declarations directly.
/// </summary>
internal sealed class RoleService(
    IRoleRepository repository,
    IEnumerable<IOwnerKind> ownerKinds,
    IEnumerable<IRoleOwner> roleOwners,
    IEnumerable<ISectionPermissions> sectionPermissions,
    IEnumerable<IEntityNameContributor> names,
    ISystemRoleService systemRoles,
    IUserService users,
    IAuditLogService audit,
    IGoogleGroupSync groupSync,
    IClock clock,
    IStringLocalizer<RolesResource> localizer,
    IStringLocalizerFactory localizers,
    ICurrentUserContext caller,
    ILogger<RoleService> logger) : IRoleManagementService
{
    internal const string ExportSection = "Roles";
    internal const string AuditSubjectType = "Role";
    internal const string ImportJobName = "RoleImport";

    public async Task<IReadOnlyList<RoleInfo>> GetRolesAsync(CancellationToken ct = default) =>
        [.. (await repository.GetAllAsync(ct)).Select(ToInfo)];

    public async Task<bool> CanManageAsync(Owner owner, Guid userId, CancellationToken ct = default)
    {
        if (await HasSystemRoleAsync(userId, ct, RoleNames.Admin, RolesSystemRoles.RolesAdmin))
            return true;

        var tree = await GetTreeAsync(owner.Kind, ct);
        return Coordinates(owner, tree, CoordinatorOf(await repository.GetAllAsync(ct), owner.Kind, userId));
    }

    public Task<IReadOnlyList<OwnerView>> GetOwnersAsync(CancellationToken ct = default) =>
        ListOwnersAsync(null, ct);

    public Task<IReadOnlyList<OwnerView>> GetManagedOwnersAsync(Guid userId, CancellationToken ct = default) =>
        ListOwnersAsync(userId, ct);

    private async Task<IReadOnlyList<OwnerView>> ListOwnersAsync(Guid? manager, CancellationToken ct)
    {
        var owners = new List<OwnerView>();
        var checkCoordinator = manager.HasValue && !await HasSystemRoleAsync(manager.Value, ct, RoleNames.Admin, RolesSystemRoles.RolesAdmin);
        var roles = checkCoordinator ? await repository.GetAllAsync(ct) : [];
        foreach (var section in roleOwners)
        {
            var tree = await GetTreeAsync(section.Kind, ct);
            var coordinated = checkCoordinator ? CoordinatorOf(roles, section.Kind, manager!.Value) : [];
            foreach (var info in await section.ListAsync(ct))
            {
                var node = tree.GetValueOrDefault(info.Id);
                var active = node is { IsActive: true, IsSystem: false };
                var owner = new Owner(section.Kind, info.Id);
                if (manager.HasValue && (!active || checkCoordinator && !Coordinates(owner, tree, coordinated))) continue;
                owners.Add(new OwnerView(owner, info.Key, info.Name, info.Url, info.IsHidden, active, node?.ParentId));
            }
        }

        return owners;
    }

    public async Task<IReadOnlyList<RoleInfo>> GetVisibleRolesAsync(Guid userId, CancellationToken ct = default)
    {
        var roles = await repository.GetAllAsync(ct);
        var owners = (await GetOwnersAsync(ct)).ToDictionary(o => o.Owner);
        var seesAll = await HasSystemRoleAsync(userId, ct, RoleNames.Admin, RolesSystemRoles.RolesAdmin, RoleNames.Board);
        var trees = new Dictionary<string, Dictionary<Guid, OwnerNode>>(StringComparer.Ordinal);
        var coordinated = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        foreach (var kind in owners.Keys.Select(o => o.Kind).Distinct(StringComparer.Ordinal))
        {
            trees[kind] = await GetTreeAsync(kind, ct);
            coordinated[kind] = CoordinatorOf(roles, kind, userId);
        }

        return [.. roles
            .Where(r => owners.TryGetValue(OwnerOf(r), out var o) && o.IsActive
                        && ((r.IsPublic && !o.IsHidden) || seesAll
                            || Coordinates(o.Owner, trees[o.Owner.Kind], coordinated[o.Owner.Kind])))
            .Select(ToInfo)];
    }

    public async Task<IReadOnlyList<Guid>> GetContactsAsync(Owner owner, CancellationToken ct = default)
    {
        var roles = await repository.GetAllAsync(ct);
        var tree = await GetTreeAsync(owner.Kind, ct);
        var visited = new HashSet<Guid>();
        for (var node = tree.GetValueOrDefault(owner.Id); node is not null && visited.Add(node.Id);
             node = node.ParentId is { } parentId ? tree.GetValueOrDefault(parentId) : null)
        {
            var holders = roles
                .Where(r => r.IsCoordinator && OwnedBy(r, new Owner(owner.Kind, node.Id)))
                .SelectMany(r => r.Assignments.OrderBy(a => a.Slot).Select(a => a.UserId))
                .ToList();
            if (holders.Count > 0)
                return holders;
        }

        return [];
    }

    public async Task<IReadOnlyList<Permission>> GetPermissionChoicesAsync(Owner owner, CancellationToken ct = default)
    {
        var topLevel = (await GetTreeAsync(owner.Kind, ct)).GetValueOrDefault(owner.Id)?.ParentId is null;
        return [.. sectionPermissions
            .SelectMany(s => s.Permissions)
            .Where(p => p.OwnerKinds.Contains(owner.Kind, StringComparer.Ordinal) && (topLevel || !p.TopLevelOnly))
            .Select(p => p with { Title = Title(p), Blurb = localizers.Create(p.Resource)[p.Blurb].Value })];
    }

    private static HashSet<Guid> CoordinatorOf(IEnumerable<Role> roles, string kind, Guid userId) =>
        [.. roles
            .Where(r => r.IsCoordinator
                        && string.Equals(r.OwnerKind, kind, StringComparison.Ordinal)
                        && r.Assignments.Any(a => a.UserId == userId))
            .Select(r => r.OwnerId)];

    /// <summary>A coordinator role on the owner or an ancestor, counted only on active, non-system owners.</summary>
    private static bool Coordinates(Owner owner, Dictionary<Guid, OwnerNode> tree, HashSet<Guid> coordinatorOf)
    {
        var visited = new HashSet<Guid>();
        for (var node = tree.GetValueOrDefault(owner.Id); node is not null && visited.Add(node.Id);
             node = node.ParentId is { } parentId ? tree.GetValueOrDefault(parentId) : null)
        {
            if (node.IsActive && !node.IsSystem && coordinatorOf.Contains(node.Id))
                return true;
        }

        return false;
    }

    public async Task<RoleResult> CreateAsync(Owner owner, RoleInput input, CancellationToken ct = default)
    {
        var actorUserId = await RequireCallerAsync(ct);
        var tree = await GetTreeAsync(owner.Kind, ct);
        if (!tree.TryGetValue(owner.Id, out var node) || FindOwnerSection(owner.Kind) is null)
            return Refuse(localizer["Roles_Refusal_NoOwner"]);
        if (OwnerStateRefusal(node) is { } ownerRefusal)
            return Refuse(ownerRefusal);
        if (!await CanTouchAsync(owner, input.IsCoordinator, actorUserId, ct))
            return Refuse(localizer["Roles_Refusal_NotAllowed"]);

        var roles = await repository.GetAllAsync(ct);
        if (InputRefusal(input, owner.Kind, node, [.. roles.Where(r => OwnedBy(r, owner))], excluding: null) is { } refusal)
            return Refuse(refusal);
        var group = await GroupChangeAsync(input.GoogleGroup, current: null, roles, actorUserId, ct);
        if (group.Refusal is { } groupRefusal)
            return Refuse(groupRefusal);

        var now = clock.GetCurrentInstant();
        var role = new Role
        {
            Id = Guid.NewGuid(),
            OwnerKind = owner.Kind,
            OwnerId = owner.Id,
            CreatedAt = now,
        };
        Apply(role, input, now);
        role.GoogleGroupPrefix = group.Prefix;
        await repository.AddAsync(role, ct);
        ct = CancellationToken.None; // stored: its audit and sync request must follow

        await audit.LogAsync(RolesAuditActions.RoleCreated, AuditSubjectType, role.Id,
            $"Role '{role.Name}' created on {await OwnerNameAsync(owner, ct)}{PermissionText(role)}{GroupText(role)}",
            actorUserId, targetId: owner.Id, targetType: owner.Kind);
        await RequestGroupSyncAsync(role);

        return new(ToInfo(role), Warning: group.Warning);
    }

    public async Task<RoleResult> UpdateAsync(Guid roleId, RoleInput input, CancellationToken ct = default)
    {
        var actorUserId = await RequireCallerAsync(ct);
        var roles = await repository.GetAllAsync(ct);
        var role = roles.FirstOrDefault(r => r.Id == roleId);
        if (role is null)
            return Refuse(localizer["Roles_Refusal_NoRole"]);

        var owner = OwnerOf(role);
        if (!await CanTouchAsync(owner, role.IsCoordinator || input.IsCoordinator, actorUserId, ct))
            return Refuse(localizer["Roles_Refusal_NotAllowed"]);
        if (role.IsCoordinator != input.IsCoordinator && role.Assignments.Count > 0)
            return Refuse(localizer["Roles_Refusal_CoordinatorHasHolders"]);
        if (input.SlotCount < role.Assignments.Count || role.Assignments.Any(a => a.Slot >= input.SlotCount))
            return Refuse(localizer["Roles_Refusal_SlotsInUse"]);

        var tree = await GetTreeAsync(owner.Kind, ct);
        if (!tree.TryGetValue(owner.Id, out var node))
            return Refuse(localizer["Roles_Refusal_NoOwner"]);
        if (OwnerStateRefusal(node) is { } ownerRefusal)
            return Refuse(ownerRefusal);
        // A stored key no section declares any more (renamed or retired) is dropped, never refused: a refusal would
        // lock the role against every edit that sends its keys back unchanged.
        var declared = sectionPermissions.SelectMany(s => s.Permissions).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        input = input with
        {
            PermissionKeys = [.. input.PermissionKeys.Where(key =>
                declared.Contains(key) || !role.PermissionKeys.Contains(key, StringComparer.Ordinal))],
        };
        if (InputRefusal(input, owner.Kind, node, [.. roles.Where(r => OwnedBy(r, owner))], excluding: role.Id) is { } refusal)
            return Refuse(refusal);
        var group = await GroupChangeAsync(input.GoogleGroup, role.GoogleGroupPrefix, roles.Where(r => r.Id != roleId), actorUserId, ct);
        if (group.Refusal is { } groupRefusal)
            return Refuse(groupRefusal);

        var permissionsBefore = PermissionText(role);
        var groupBefore = role.GoogleGroupPrefix;
        Apply(role, input, clock.GetCurrentInstant());
        role.GoogleGroupPrefix = group.Prefix;
        await repository.UpdateAsync(role, ct);
        ct = CancellationToken.None; // stored: its audit and sync request must follow

        var permissionsAfter = PermissionText(role);
        var change = string.Equals(permissionsBefore, permissionsAfter, StringComparison.Ordinal)
            ? string.Empty
            : $"; permissions changed from{(permissionsBefore.Length == 0 ? " none" : permissionsBefore)} to{(permissionsAfter.Length == 0 ? " none" : permissionsAfter)}";
        var groupChanged = !string.Equals(groupBefore, role.GoogleGroupPrefix, StringComparison.Ordinal);
        if (groupChanged)
            change += role.GoogleGroupEmail is { } email ? $"; email group set to {email}" : "; email group cleared";
        await audit.LogAsync(RolesAuditActions.RoleUpdated, AuditSubjectType, role.Id,
            $"Role '{role.Name}' on {await OwnerNameAsync(owner, ct)} updated{change}",
            actorUserId, targetId: owner.Id, targetType: owner.Kind);
        if (groupChanged)
            await RequestGroupSyncAsync(role);

        return new(ToInfo(role), Warning: group.Warning);
    }

    public async Task<RoleResult> DeleteAsync(Guid roleId, CancellationToken ct = default)
    {
        var actorUserId = await RequireCallerAsync(ct);
        var role = (await repository.GetAllAsync(ct)).FirstOrDefault(r => r.Id == roleId);
        if (role is null)
            return Refuse(localizer["Roles_Refusal_NoRole"]);

        var owner = OwnerOf(role);
        if (!await CanTouchAsync(owner, role.IsCoordinator, actorUserId, ct))
            return Refuse(localizer["Roles_Refusal_NotAllowed"]);

        if (!await repository.DeleteAsync(roleId, ct))
            return Refuse(localizer["Roles_Refusal_NoRole"]);

        await audit.LogAsync(RolesAuditActions.RoleDeleted, AuditSubjectType, role.Id,
            $"Role '{role.Name}' on {await OwnerNameAsync(owner, ct)} deleted with {role.Assignments.Count} holder(s)",
            actorUserId, targetId: owner.Id, targetType: owner.Kind);

        return new(ToInfo(role));
    }

    public async Task<RoleResult> AssignAsync(Guid roleId, Guid userId, CancellationToken ct = default)
    {
        var actorUserId = await RequireCallerAsync(ct);
        var role = (await repository.GetAllAsync(ct)).FirstOrDefault(r => r.Id == roleId);
        if (role is null)
            return Refuse(localizer["Roles_Refusal_NoRole"]);

        var owner = OwnerOf(role);
        if (!await CanTouchAsync(owner, role.IsCoordinator, actorUserId, ct))
            return Refuse(localizer["Roles_Refusal_NotAllowed"]);
        var person = await users.GetUserInfoAsync(userId, ct);
        if (person is null)
            return Refuse(localizer["Roles_Refusal_NoPerson"]);
        userId = person.Id;
        if (role.Assignments.Any(a => a.UserId == userId))
            return Refuse(localizer["Roles_Refusal_AlreadyHolds"]);

        var taken = role.Assignments.Select(a => a.Slot).ToHashSet();
        var slot = Enumerable.Range(0, role.SlotCount).Cast<int?>().FirstOrDefault(s => !taken.Contains(s!.Value));
        if (slot is null)
            return Refuse(localizer["Roles_Refusal_Full"]);

        if (FindOwnerSection(owner.Kind) is not { } ownerSection)
            return Refuse(localizer["Roles_Refusal_NoOwner"]);
        if (await ownerSection.EnsureMemberAsync(owner.Id, userId, actorUserId, ct) is { } ownerRefusal)
            return Refuse(ownerRefusal);

        var assignment = new RoleAssignment
        {
            Id = Guid.NewGuid(),
            RoleId = role.Id,
            UserId = userId,
            Slot = slot.Value,
            AssignedAt = clock.GetCurrentInstant(),
        };
        if (!await repository.AddAssignmentAsync(assignment, ct))
            return Refuse(localizer["Roles_Refusal_Conflict"]);

        await audit.LogAsync(RolesAuditActions.HolderAdded, AuditSubjectType, role.Id,
            $"Assigned to role '{role.Name}' on {await OwnerNameAsync(owner, ct)}",
            actorUserId, targetId: userId, targetType: AuditSubjectTypes.User);
        await RequestGroupSyncAsync(role);

        role.Assignments.Add(assignment);
        return new(ToInfo(role));
    }

    public async Task<RoleResult> UnassignAsync(Guid roleId, Guid userId, CancellationToken ct = default)
    {
        var actorUserId = await RequireCallerAsync(ct);
        var role = (await repository.GetAllAsync(ct)).FirstOrDefault(r => r.Id == roleId);
        if (role is null)
            return Refuse(localizer["Roles_Refusal_NoRole"]);

        var owner = OwnerOf(role);
        if (!await CanTouchAsync(owner, role.IsCoordinator, actorUserId, ct))
            return Refuse(localizer["Roles_Refusal_NotAllowed"]);
        if (!await repository.RemoveAssignmentAsync(roleId, userId, ct))
            return Refuse(localizer["Roles_Refusal_NotHolder"]);

        if (role.Assignments.FirstOrDefault(a => a.UserId == userId) is { } removed)
            role.Assignments.Remove(removed);

        await audit.LogAsync(RolesAuditActions.HolderRemoved, AuditSubjectType, role.Id,
            $"Unassigned from role '{role.Name}' on {await OwnerNameAsync(owner, ct)}",
            actorUserId, targetId: userId, targetType: AuditSubjectTypes.User);
        await RequestGroupSyncAsync(role);

        return new(ToInfo(role));
    }

    public async Task RemoveAsync(Owner owner, Guid userId, Guid actorUserId, CancellationToken ct = default)
    {
        var roles = (await repository.GetAllAsync(ct))
            .Where(r => OwnedBy(r, owner) && r.Assignments.Any(a => a.UserId == userId))
            .ToDictionary(r => r.Id);
        if (roles.Count == 0)
            return;

        var removed = await repository.RemoveAssignmentsAsync(userId, roles.Keys, ct);
        var ownerName = await OwnerNameAsync(owner, ct);
        foreach (var roleId in removed)
        {
            await audit.LogAsync(RolesAuditActions.HolderRemoved, AuditSubjectType, roleId,
                $"Unassigned from role '{roles[roleId].Name}' on {ownerName} on leaving",
                actorUserId, targetId: userId, targetType: AuditSubjectTypes.User);
            await RequestGroupSyncAsync(roles[roleId]);
        }
    }

    public async Task<string?> ImportAsync(Owner owner, RoleImport import, Guid? actorUserId, CancellationToken ct = default)
    {
        var roles = await repository.GetAllAsync(ct);
        if (roles.Any(r => r.Id == import.Id))
            return null;

        if (!(await GetTreeAsync(owner.Kind, ct)).TryGetValue(owner.Id, out var node))
            return $"Owner {owner.Kind}/{owner.Id} does not exist.";
        if (!node.IsActive)
            return $"Owner {owner.Kind}/{owner.Id} is inactive.";
        if (node.IsSystem)
            return $"Owner {owner.Kind}/{owner.Id} is a system owner.";
        if (import.Holders.Select(h => h.UserId).Distinct().Count() != import.Holders.Count)
            return "A person is listed twice.";

        var siblings = roles.Where(r => OwnedBy(r, owner)).ToList();
        var now = clock.GetCurrentInstant();
        var match = siblings.FirstOrDefault(r => string.Equals(r.Name, import.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        var isNew = match is null;
        Role role;
        List<RoleAssignment> added;
        if (match is null)
        {
            var input = new RoleInput(import.Name, null, import.Description, import.SlotCount, import.Priorities,
                import.SortOrder, import.Period, import.EstimatedHours, import.IsPublic, import.IsCoordinator, []);
            if (InputRefusal(input, owner.Kind, node, siblings, excluding: null) is { } refusal)
                return refusal;
            if (import.Holders.Any(h => h.Slot < 0 || h.Slot >= import.SlotCount)
                || import.Holders.Select(h => h.Slot).Distinct().Count() != import.Holders.Count)
                return "Holder slots must be distinct and within the slot count.";

            role = new Role { Id = import.Id, OwnerKind = owner.Kind, OwnerId = owner.Id, CreatedAt = now };
            Apply(role, input, now);
            added = [.. import.Holders.Select(h => NewAssignment(role.Id, h.UserId, h.Slot, h.AssignedAt))];
        }
        else
        {
            if (match.IsCoordinator != import.IsCoordinator)
                return $"The role '{match.Name}' made here differs on coordinator.";
            if (match.IsPublic != import.IsPublic)
                return $"The role '{match.Name}' made here differs on public visibility.";

            var missing = import.Holders.Where(h => match.Assignments.All(a => a.UserId != h.UserId)).ToList();
            var taken = match.Assignments.Select(a => a.Slot).ToHashSet();
            var free = Enumerable.Range(0, match.SlotCount).Where(slot => !taken.Contains(slot)).ToList();
            if (free.Count < missing.Count)
                return $"The role '{match.Name}' made here has {free.Count} free slot(s) for {missing.Count} holder(s).";

            role = match;
            added = [.. missing.Select((h, i) => NewAssignment(role.Id, h.UserId, free[i], h.AssignedAt))];
        }

        if (!await repository.SaveWithAssignmentsAsync(role, isNew, added, ct))
            return localizer["Roles_Refusal_Conflict"];

        var ownerName = await OwnerNameAsync(owner, ct);
        if (isNew)
        {
            await AuditAsync(RolesAuditActions.RoleCreated, role.Id,
                $"Role '{role.Name}' moved to Roles on {ownerName} from its team's old roles", actorUserId, owner.Id, owner.Kind);
        }
        foreach (var assignment in added)
        {
            await AuditAsync(RolesAuditActions.HolderAdded, role.Id,
                $"Moved into role '{role.Name}' on {ownerName} from its team's old roles", actorUserId,
                assignment.UserId, AuditSubjectTypes.User);
        }

        return null;
    }

    public async Task SeedCoordinatorsAsync(Owner owner, IReadOnlyList<Guid> userIds, CancellationToken ct = default)
    {
        var role = (await repository.GetAllAsync(ct)).FirstOrDefault(r => r.IsCoordinator && OwnedBy(r, owner));
        var isNew = role is null;
        var now = clock.GetCurrentInstant();
        role ??= new Role
        {
            Id = Guid.NewGuid(),
            OwnerKind = owner.Kind,
            OwnerId = owner.Id,
            Name = "Coordinator",
            Slug = SlugHelper.GenerateSlug("Coordinator"),
            SlotCount = 0,
            IsCoordinator = true,
            CreatedAt = now,
        };

        var missing = userIds.Distinct().Where(id => role.Assignments.All(a => a.UserId != id)).ToList();
        if (!isNew && missing.Count == 0)
            return;

        var taken = role.Assignments.Select(a => a.Slot).ToHashSet();
        var free = Enumerable.Range(0, role.SlotCount + missing.Count).Where(slot => !taken.Contains(slot)).Take(missing.Count).ToList();
        role.SlotCount = Math.Max(Math.Max(role.SlotCount, 1), free.Count == 0 ? 0 : free[^1] + 1);
        role.Priorities = [.. Enumerable.Range(0, role.SlotCount)
            .Select(i => i < role.Priorities.Count ? role.Priorities[i] : SlotPriority.None)];
        role.UpdatedAt = now;

        await repository.SaveWithAssignmentsAsync(role, isNew,
            [.. missing.Select((id, i) => NewAssignment(role.Id, id, free[i], now))], ct);
    }

    private static RoleAssignment NewAssignment(Guid roleId, Guid userId, int slot, Instant assignedAt) => new()
    {
        Id = Guid.NewGuid(),
        RoleId = roleId,
        UserId = userId,
        Slot = slot,
        AssignedAt = assignedAt,
    };

    private Task AuditAsync(AuditActionDefinition action, Guid roleId, string description, Guid? actorUserId,
        Guid targetId, string targetType) =>
        actorUserId is { } actor
            ? audit.LogAsync(action, AuditSubjectType, roleId, description, actor, targetId, targetType)
            : audit.LogAsync(action, AuditSubjectType, roleId, description, ImportJobName, targetId, targetType);

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        var held = (await repository.GetAllAsync(ct))
            .SelectMany(r => r.Assignments.Where(a => a.UserId == userId).Select(a => (Role: r, Assignment: a)))
            .OrderBy(x => x.Assignment.AssignedAt)
            .ToList();
        var ownerNames = await ResolveNamesAsync([.. held.Select(x => x.Role.OwnerId).Distinct()], ct);

        return
        [
            new UserDataSlice(ExportSection, held.Select(x => new
            {
                Owner = ownerNames.GetValueOrDefault(x.Role.OwnerId) ?? x.Role.OwnerKind,
                Role = x.Role.Name,
                AssignedAt = x.Assignment.AssignedAt.ToIso8601(),
            }).ToList()),
        ];
    }

    public async Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        await repository.RemoveAssignmentsAsync(userId, roleIds: null, ct);

    public async Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct)
    {
        var moved = await repository.ReassignUserAsync(mergedFromUserId, mergedToUserId, ct);
        if (moved == 0)
            return;

        await audit.LogAsync(RolesAuditActions.HolderAdded, AuditSubjectTypes.User, mergedToUserId,
            $"Took over {moved} role slot(s) from merged account {mergedFromUserId}",
            actorUserId, targetId: mergedFromUserId, targetType: AuditSubjectTypes.User);
    }

    /// <summary>The caller's account, the survivor for a merged-away cookie; the system and nobody are refused.</summary>
    private async Task<Guid> RequireCallerAsync(CancellationToken ct) =>
        caller.UserId is { } id && (await users.GetUserInfoAsync(id, ct))?.Id is { } userId
            ? userId
            : throw new AccessDeniedException("Only a signed-in member changes roles.");

    public async Task<bool> CanTouchAsync(Owner owner, bool coordinatorRole, CancellationToken ct = default) =>
        await CanTouchAsync(owner, coordinatorRole, await RequireCallerAsync(ct), ct);

    private async Task<bool> CanTouchAsync(Owner owner, bool coordinatorRole, Guid userId, CancellationToken ct) =>
        coordinatorRole
            ? await HasSystemRoleAsync(userId, ct, RoleNames.Admin, RolesSystemRoles.RolesAdmin)
            : await CanManageAsync(owner, userId, ct);

    private async Task<bool> HasSystemRoleAsync(Guid userId, CancellationToken ct, params string[] roleNames) =>
        (await systemRoles.GetActiveForUserAsync(userId, ct)).Any(r => roleNames.Contains(r.RoleName, StringComparer.Ordinal));

    /// <summary>Roles are added and changed only on active, non-system owners; deleting and emptying stay open.</summary>
    private string? OwnerStateRefusal(OwnerNode node) =>
        node.IsSystem ? localizer["Roles_Refusal_SystemOwner"].Value
        : !node.IsActive ? localizer["Roles_Refusal_InactiveOwner"].Value
        : null;

    private string? InputRefusal(RoleInput input, string ownerKind, OwnerNode owner, IReadOnlyList<Role> siblings, Guid? excluding)
    {
        var others = siblings.Where(r => r.Id != excluding).ToList();

        if (string.IsNullOrWhiteSpace(input.Name))
            return localizer["Roles_Refusal_NoName"];
        if (input.Name.Trim().EnumerateRunes().Count() > 100)
            return localizer["Roles_Refusal_NameTooLong"];
        if (others.Any(r => string.Equals(r.Name, input.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            return localizer["Roles_Refusal_NameTaken"];

        var slug = SlugHelper.GenerateSlug(input.Name.Trim());
        var customSlug = string.IsNullOrWhiteSpace(input.CustomSlug) ? null : SlugHelper.GenerateSlug(input.CustomSlug);
        if (slug.Length == 0)
            return localizer["Roles_Refusal_NameNoLetters"];
        if (customSlug is { Length: 0 })
            return localizer["Roles_Refusal_LinkNoLetters"];
        if (customSlug is { Length: > 100 })
            return localizer["Roles_Refusal_LinkTooLong"];
        if (!string.IsNullOrWhiteSpace(input.Description) && input.Description.EnumerateRunes().Count() > 2000)
            return localizer["Roles_Refusal_DescriptionTooLong"];
        var taken = others.SelectMany(r => new[] { r.Slug, r.CustomSlug }).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (taken.Contains(slug) || (customSlug is not null && (taken.Contains(customSlug) || string.Equals(customSlug, slug, StringComparison.Ordinal))))
            return localizer["Roles_Refusal_LinkTaken"];

        if (input.SlotCount < 1)
            return localizer["Roles_Refusal_NoSlots"];
        // Count separators and default priorities before allocating from the submitted slot count.
        var prioritiesLength = (long)input.SlotCount - 1
            + (long)Math.Max(input.SlotCount - input.Priorities.Count, 0) * nameof(SlotPriority.None).Length;
        if (prioritiesLength > 500)
            return localizer["Roles_Refusal_PrioritiesTooLong"];
        foreach (var priority in input.Priorities.Take(input.SlotCount))
        {
            if (!Enum.IsDefined(priority))
                return localizer["Roles_Refusal_Priorities"];
            prioritiesLength += priority.ToString().Length;
            if (prioritiesLength > 500)
                return localizer["Roles_Refusal_PrioritiesTooLong"];
        }
        if (input.EstimatedHours is < 0)
            return localizer["Roles_Refusal_NegativeHours"];
        if (!Enum.IsDefined(input.Period))
            return localizer["Roles_Refusal_Period"];

        if (input.IsCoordinator && others.Any(r => r.IsCoordinator))
            return localizer["Roles_Refusal_SecondCoordinator"];
        if (input.IsCoordinator && input.PermissionKeys.Count > 0)
            return localizer["Roles_Refusal_CoordinatorKeys"];

        var catalog = sectionPermissions.SelectMany(s => s.Permissions).ToDictionary(p => p.Key, StringComparer.Ordinal);
        foreach (var key in input.PermissionKeys)
        {
            if (!catalog.TryGetValue(key, out var permission))
                return localizer["Roles_Refusal_UnknownPermission", key];
            if (!permission.OwnerKinds.Contains(ownerKind, StringComparer.Ordinal))
                return localizer["Roles_Refusal_PermissionNotHere", Title(permission)];
            if (permission.TopLevelOnly && owner.ParentId is not null)
                return localizer["Roles_Refusal_PermissionTopLevel", Title(permission)];
        }

        return null;
    }

    private sealed record GroupChange(string? Prefix = null, string? Refusal = null, string? Warning = null);

    /// <summary>The address as a local part on our domain; a change needs Admin or RolesAdmin, since the group's members become the role's holders.</summary>
    private async Task<GroupChange> GroupChangeAsync(string? value, string? current, IEnumerable<Role> otherRoles, Guid actorUserId, CancellationToken ct)
    {
        var prefix = value?.Trim().ToLowerInvariant() is { Length: > 0 } typed ? typed : null;
        if (prefix is not null && prefix.EndsWith($"@{DomainConstants.GoogleGroupDomain}", StringComparison.Ordinal))
            prefix = prefix[..prefix.IndexOf('@', StringComparison.Ordinal)];
        if (prefix is not null && (prefix.Length > 64 || !GroupPrefixPattern.IsMatch(prefix)))
            return new(Refusal: $"Use only lowercase letters, numbers and hyphens for the email address, on {DomainConstants.GoogleGroupDomain}.");
        if (string.Equals(prefix, current, StringComparison.Ordinal))
            return new(prefix);
        if (!await HasSystemRoleAsync(actorUserId, ct, RoleNames.Admin, RolesSystemRoles.RolesAdmin))
            return new(Refusal: localizer["Roles_Refusal_NotAllowed"]);
        if (prefix is null)
            return new();
        // Roles cannot share one group: whose holders would it hold? Other sections' claims only warn.
        if (otherRoles.Any(r => string.Equals(r.GoogleGroupPrefix, prefix, StringComparison.Ordinal)))
            return new(Refusal: "Another role already uses this email address.");

        var email = $"{prefix}@{DomainConstants.GoogleGroupDomain}";
        return await groupSync.IsClaimedAsync(email, ct)
            ? new(prefix, Warning: $"{email} is already in use elsewhere in Humans. Saved, but Google stops syncing its members until only one thing uses it.")
            : new(prefix);
    }

    /// <summary>Deferred and best effort: the change is stored, and the hourly sync catches a missed request.</summary>
    private async Task RequestGroupSyncAsync(Role role)
    {
        if (role.GoogleGroupEmail is not { } email)
            return;
        try
        {
            await groupSync.RequestSyncAsync(email);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to request a Google group sync for role {RoleId}", role.Id);
        }
    }

    private static string GroupText(Role role) =>
        role.GoogleGroupEmail is { } email ? $" with email group {email}" : string.Empty;

    /// <summary>Same rule as a team's, workgroup's or governance body's group name.</summary>
    private static readonly Regex GroupPrefixPattern =
        new("^[a-z0-9]([a-z0-9-]*[a-z0-9])?$", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));

    private static void Apply(Role role, RoleInput input, Instant now)
    {
        role.Name = input.Name.Trim();
        role.Slug = SlugHelper.GenerateSlug(role.Name);
        role.CustomSlug = string.IsNullOrWhiteSpace(input.CustomSlug) ? null : SlugHelper.GenerateSlug(input.CustomSlug);
        role.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description;
        role.SlotCount = input.SlotCount;
        role.Priorities = [.. Enumerable.Range(0, input.SlotCount)
            .Select(i => i < input.Priorities.Count ? input.Priorities[i] : SlotPriority.None)];
        role.SortOrder = input.SortOrder;
        role.Period = input.Period;
        role.EstimatedHours = input.EstimatedHours;
        role.IsPublic = input.IsPublic;
        role.IsCoordinator = input.IsCoordinator;
        role.PermissionKeys = input.IsCoordinator ? [] : [.. input.PermissionKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        role.UpdatedAt = now;
    }

    private IRoleOwner? FindOwnerSection(string kind) =>
        roleOwners.FirstOrDefault(o => string.Equals(o.Kind, kind, StringComparison.Ordinal));

    private async Task<Dictionary<Guid, OwnerNode>> GetTreeAsync(string kind, CancellationToken ct)
    {
        var ownerKind = ownerKinds.FirstOrDefault(k => string.Equals(k.Kind, kind, StringComparison.Ordinal));
        return ownerKind is null ? [] : (await ownerKind.GetOwnersAsync(ct)).ToDictionary(n => n.Id);
    }

    private async Task<string> OwnerNameAsync(Owner owner, CancellationToken ct) =>
        (await ResolveNamesAsync([owner.Id], ct)).GetValueOrDefault(owner.Id) ?? $"{owner.Kind} {owner.Id}";

    private async Task<Dictionary<Guid, string>> ResolveNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        if (ids.Count == 0)
            return result;
        foreach (var contributor in names)
        {
            foreach (var (id, name) in await contributor.ResolveNamesAsync(ids, ct))
                result.TryAdd(id, name.DisplayName);
        }

        return result;
    }

    private static string PermissionText(Role role) =>
        role.PermissionKeys.Count == 0 ? string.Empty : $" with {string.Join(", ", role.PermissionKeys)}";

    private static bool OwnedBy(Role role, Owner owner) =>
        role.OwnerId == owner.Id && string.Equals(role.OwnerKind, owner.Kind, StringComparison.Ordinal);

    private static Owner OwnerOf(Role role) => new(role.OwnerKind, role.OwnerId);

    private static RoleResult Refuse(string refusal) => new(Refusal: refusal);

    private string Title(Permission permission) => localizers.Create(permission.Resource)[permission.Title].Value;

    internal static RoleInfo ToInfo(Role role) => new(
        role.Id,
        OwnerOf(role),
        role.Name,
        role.Slug,
        role.CustomSlug,
        role.Description,
        role.SlotCount,
        [.. role.Priorities],
        role.SortOrder,
        role.Period,
        role.EstimatedHours,
        role.IsPublic,
        role.IsCoordinator,
        [.. role.PermissionKeys],
        [.. role.Assignments.OrderBy(a => a.Slot).Select(a => new RoleHolder(a.UserId, a.Slot))],
        role.GoogleGroupEmail);
}
