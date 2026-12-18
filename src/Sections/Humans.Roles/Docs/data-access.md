<!-- freshness:triggers
  src/Sections/Humans.Roles/Section.cs
  src/Sections/Humans.Roles/Services/**
  src/Sections/Humans.Roles/Data/**
-->

# Roles — Data Access

## Roles

Project: `src/Sections/Humans.Roles`; services under `Services/`, repository under `Data/`.
**DbContext:** `RolesDbContext`. `RoleRepository` (Singleton) takes
`IDbContextFactory<RolesDbContext>`. Owns `role_definitions`, `role_assignments`.

### RoleService (Scoped, keyed `"roles-inner"`, inner of CachingRoleService)

Repository: `IRoleRepository`.

| Table | R/W |
|-------|-----|
| role_definitions | R/W (create, update, delete) |
| role_assignments | R/W (assign, unassign, remove on owner exit, erasure, merge reassignment) |

Implements `IRoleManagementService`, which carries `IRoleService` / `IRoleWrite` / `IRoleSeeding`, plus the
GDPR export slice `Roles` and the merge reassignment that the decorator exposes. Owner trees come
from every `IOwnerKind`, owner listings from every `IRoleOwner`, permission choices from every
`ISectionPermissions`, display names from `IEntityNameContributor`. Cross-section calls via
`ISystemRoleService` (Admin / Roles Admin check), `IUserService` (holder lookup) and
`IAuditLogService` (`RoleCreated`, `RoleUpdated`, `RoleDeleted`, `HolderAdded`, `HolderRemoved`),
`IGoogleGroupSync` (`IsClaimedAsync` for the in-use warning, `RequestSyncAsync` after holder and address changes),
plus `IClock`. No cache of its own.

### CachingRoleService (Singleton, decorator of `IRoleManagementService`)

No repository. `TrackedCache<Guid, RoleInfo>` (`Roles.Role`, warmed on startup as a hosted
service) over the keyed inner `RoleService`, resolved in a fresh scope per call. Serves
`GetRolesAsync` and `GetHoldingsAsync` from the cache; every other read passes through. Every
write, erasure and merge runs through the inner service and then `Clear()`s the whole cache, even
when the write fails after committing. Registered as `IRoleManagementService`, `IRoleService`,
`IRoleWrite`, `IRoleSeeding`, `IPermissionSource`, `IUserDataContributor`, `IUserMerge` and `ICacheStats`.

### RoleGoogleGroupSource (Scoped, `IGoogleGroupMembershipSource`)

No repository. Reads `IRoleService.GetRolesAsync` (the cache) and returns each role's email group
with its holders as the expected members. Owns no tables.
