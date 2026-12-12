# Containers — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `ContainerController` | Class | `[Authorize]` (authenticated) | — |
| `InventoryController` | Class | `CityPlanningMapAdmin` | Admin, Camps Admin or City Planning team. Inventory writes repeat this check in the service. |
| `Service` writes | In-service | `ContainersCaller.RequireAsync(campId, eventId, ContainerOperation.{Manage, Place})`; throws `AccessDeniedException` (Forbid) | Same rules as the handler below |
| `ContainerController` index page | In-method | `authorizationService.AuthorizeAsync(User, target, ContainerOperationRequirement.{Manage, Place})` | Resource-based (see handler below) |

## Resource-Based Authorization Handler

| Handler | Requirement | Resource | Path |
|---|---|---|---|
| `ContainerAuthorizationHandler` | `ContainerOperationRequirement` (`Manage`, `Place`) | `ContainerAuthorizationTarget` | `Authorization/ContainerAuthorizationHandler.cs` (registered in the section's own `Section.cs` DI) |
