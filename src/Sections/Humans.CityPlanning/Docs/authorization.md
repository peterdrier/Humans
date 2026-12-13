# CityPlanning — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `CityPlanningHub` | Class | Authentication plus `AppAccess` (`UserState.Active`), including negotiation and connection; no role bypass | — |
| `CityPlanningController` | Class | `[Authorize]` (authenticated) | — |
| `CityPlanningController.FollowPlacementSchedule` / `UpdatePlacementSchedule` (POST `BarrioMap/Admin/...`) | Action | `Admin, CampsAdmin`, or a city-planning team member | `PolicyNames.CityPlanningMapAdmin` |
| `CityPlanningController` runtime guards | In-method | Map-admin gate = `AuthorizeAsync(User, PolicyNames.CityPlanningMapAdmin)`; plus lead-of-camp and container-placement-phase checks | `CityPlanningMapAdmin` policy + `CityPlanningService` |
| `CityPlanningApiController` | Class | `[Authorize]` (authenticated) | — |
| `CityPlanningApiController` runtime guards | In-method | Map-admin gate on the polygon export only | `CityPlanningMapAdmin` policy |
| `CityPlanningService` polygon writes | In-service | `CityPlanningCaller`: save needs a map admin or `CanUserEditAsync`, restore a map admin; throws `AccessDeniedException` (Forbid) | Container placement writes and the container export are checked inside Containers (`ContainersCaller`) |

## Policy Handler

| Handler | Requirement | Policy | Path |
|---|---|---|---|
| `CityPlanningMapAdminHandler` | `CityPlanningMapAdminRequirement` | `PolicyNames.CityPlanningMapAdmin` — an adapter over `CityPlanningCaller.IsMapAdminAsync`: the caller's active `Admin` or `CampsAdmin` role, otherwise city-planning team membership. Gates the `/Settings#city-planning` tab and is the map-admin gate both controllers ask in-method. | `Authorization/CityPlanningMapAdminHandler.cs` (policy registered in `Section.cs`, handler in `Section.cs`) |
