# Permissions — Data Access

## Permissions

Project: `src/Sections/Humans.Permissions`. Owns no tables, no `DbContext`, no repository.
The permission catalog and owner trees are assembled at runtime from other sections'
contributions.

### PermissionService (Scoped)

No repository. Implements `IPermissionService` and `IPermissionLookup`. Builds the permission catalog once per scope from
every `ISectionPermissions` registration, reads each owner tree through the matching `IOwnerKind`,
reads active holdings from each `IPermissionSource` (Auth's system-wide holdings included), and checks
admin roles through Auth's `ISystemRoleService` (`GetActiveForUserAsync`). No direct DB access, no `IMemoryCache`.
Its in-section callers are `PermissionHandler` (Scoped `IAuthorizationHandler`, which first resolves the signed-in id to the surviving account through `IUserService`) and `PermissionOverviewService`.

### PermissionOverviewService (Scoped)

No repository. Implements internal `IPermissionOverviewService` for `PermissionsController`
(`/Permissions/Admin`). Reads the declared permissions from every `ISectionPermissions`, the same owner trees and
holdings (system-wide ones shown as global grants), admin-role holders through `ISystemRoleService.GetActiveUserIdsInRoleAsync`, and owner
names through `IEntityNameContributor`.
