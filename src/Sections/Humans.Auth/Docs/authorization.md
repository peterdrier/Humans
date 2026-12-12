# Auth — Authorization

`Humans.Auth` is a horizontal (cross-cutting) section — see `docs/architecture/peters-hard-rules.md`. It owns the system-role resource handler consumed by its own `SystemRolesController` (`AddRole`/`RevokeRole`), and serves the system-role admin pages at their stable `/Users/Admin/...` URLs.

## Controllers

| Controller / action | Level | Roles | Policy |
|---|---|---|---|
| `SystemRolesController` | Class | `UsersAdmin, Board, Admin` | `UsersPolicies.Read` (`Roles` roster) |
| `SystemRolesController.AddRole` (GET/POST) / `RevokeRole` | Action | `UsersAdmin, Admin` | `UsersPolicies.Manage` — Board reads the roster but manages no role (`SystemRoleRules`) |
| `SystemRolesController.AddRole` (POST) / `RevokeRole` runtime guards | In-method | per target role name | `authorizationService.AuthorizeAsync(User, roleName, PolicyNames.SystemRoleManage)` — resource-based, evaluated by `SystemRoleAuthorizationHandler`. `AddRole` answers `Forbid`, `RevokeRole` answers `404` so a denied actor cannot probe assignment ids |
| `SystemRolePermissionsController` (`Index`, `Save`) | Class | `Admin` | `PolicyNames.AdminOnly` — a role check, never a permission: whoever could tick role keys could grant themselves anything. Board reads the result on `/Permissions/Admin` |
| `SystemRolesCardViewComponent` | User part (`AdminDetail`) | `UsersAdmin, Board, Admin` | Renders only in `ProfileCardViewMode.Admin` and when the viewer passes `UsersPolicies.Read`; nothing otherwise |

## Resource-Based Authorization Handler

| Handler | Requirement | Resource | Path |
|---|---|---|---|
| `SystemRoleAuthorizationHandler` | `SystemRoleOperationRequirement` (`Manage`) | `string` (roleName) | `Authorization/SystemRoleAuthorizationHandler.cs` — also backs the named `PolicyNames.SystemRoleManage` policy registered in `AuthorizationPolicyExtensions`; call sites can reach it either via the named policy or by passing the requirement directly |

## Services check their own caller

Services read the signed-in person from `ICurrentUserContext` and ask `ISystemRoleService` (`IsUserAdminAsync` and friends) whether they may act, throwing `AccessDeniedException` otherwise (`design-rules.md`, *Authorization*). There is no separate Admin guard service: the old `IAdminAuthorizationService` was retired once every caller could ask the role cache itself.
