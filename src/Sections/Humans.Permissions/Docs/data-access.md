# Permissions — Data Access

## Permissions

Project: `src/Sections/Humans.Permissions`. Owns no tables, no `DbContext`, no repository.
The permission catalog and owner trees are assembled at runtime from other sections'
contributions.

### PermissionService (Scoped)

No repository. Implements `IPermissionService` and internal `IPermissionOverviewService`. Builds
the permission catalog once per scope from every `ISectionPermissions` registration, reads each
owner tree through the matching `IOwnerKind`, reads active holdings from each `IPermissionSource`,
resolves owner names through `IEntityNameContributor`, and checks admin roles through Auth's
`ISystemRoleService` (`GetActiveForUserAsync` and `GetActiveUserIdsInRoleAsync`). No direct DB
access, no `IMemoryCache`. `PermissionHandler` (Scoped `IAuthorizationHandler`) and
`PermissionsController` (`/Permissions/Admin`) are its in-section callers.
