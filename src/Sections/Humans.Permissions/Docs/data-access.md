# Permissions — Data Access

## Permissions

Project: `src/Sections/Humans.Permissions`. Owns no tables, no `DbContext`, no repository.
The permission catalog and owner trees are assembled at runtime from other sections'
contributions.

### PermissionService (Scoped)

No repository. Implements `IPermissionService`. Builds the permission catalog once per scope
from every `ISectionPermissions` registration, reads each owner tree through the matching
`IOwnerKind`, asks each `IPermissionSource` which owners grant the user a permission, and
checks admin roles through Auth's `ISystemRoleService` (`GetActiveForUserAsync`). No direct DB
access, no `IMemoryCache`. `PermissionHandler` (Scoped `IAuthorizationHandler`) is its only
in-section caller.
