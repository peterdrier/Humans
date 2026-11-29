<!-- freshness:triggers
  src/Sections/Humans.Roles/Controllers/**
  src/Sections/Humans.Roles/Section.cs
-->

# Roles — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `RolesController` (`/Roles`) | Class | `[Authorize]` (authenticated) | — |
| `RolesController.Index` / `Role` | Action | (authenticated via the class) | Lists only the roles `GetVisibleRolesAsync` shows the viewer: private roles and hidden owners' roles need manage rights or Admin, RolesAdmin or Board |
| `RolesController.Admin` (`/Roles/Admin`) | Action | `RolesAdmin, Board, Admin` | `RolesPolicies.Read` (read-only) |
| `RolesController.Owner` / `Add` / `Edit` / `Delete` | In-method | Admin, RolesAdmin, or a coordinator of the owner or an ancestor, else `Forbid()` | `IRoleManagementService.CanManageAsync`; the service re-checks on every write |
| `RolesController.Assign` / `Unassign` | In-method | As above; a coordinator role's holders change only for Admin and RolesAdmin | `IRoleManagementService.CanManageAsync` in the service |

Every POST carries `[ValidateAntiForgeryToken]`.
