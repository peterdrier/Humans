# Google — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `GoogleController` | Class | `[Route("Google")]` only — no class-level `[Authorize]` | — |
| `GoogleController.Resource` | Action | `Board, Admin` | `PolicyNames.BoardOrAdmin` |
| `GoogleController.Human` | Action | `UsersAdmin, Board, Admin` | `UsersPolicies.Read` |
| `GoogleController.UpdateSyncSetting` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.SyncSystemTeams` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.SyncResults` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.ActivityLog` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.CheckGroupSettings` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.GroupSettingsResults` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.RemediateGroupSettings` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.RemediateAllGroupSettings` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.AllGroups` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.LinkGroupToTeam` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.Sync` | Action | `TeamsAdmin, Board, Admin` | `TeamsPolicies.Read` |
| `GoogleController.SyncPreview` | Action | `TeamsAdmin, Board, Admin` | `TeamsPolicies.Read` (a read-only POST: it computes the diff and changes nothing) |
| `GoogleController.SyncExecute` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.SyncExecuteAll` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.ProvisionEmail` | Action | `UsersAdmin, Admin` | `UsersPolicies.Manage` |
| `GoogleController.Accounts` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.ProvisionAccount` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.SuspendAccount` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.ReactivateAccount` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.ResetPassword` / `ResetPasswordAndGenerate2Fa` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.LinkAccount` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.SyncOutbox` / `RequeueOutboxEvent` / `RequeueAllFailedOutboxEvents` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.RerunGoogleSync` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.CheckEmailRenames` / `EmailRenames` / `EmailFlagViolations` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `GoogleController.Index` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `WorkspaceIdentityController` (`[Route("Google")]`) | Class | authenticated | `[Authorize]` |
| `WorkspaceIdentityController.Set` (`WorkspaceEmail`) | Action | the signed-in member, on their own rows only | class `[Authorize]` plus `[AllowBeforeActiveMembership]` on the action; target is the current user |
| `WorkspaceIdentityController.AdminSet` (`Admin/{id:guid}/WorkspaceEmail`) | Action | `UsersAdmin, Admin` | `UsersPolicies.Manage` |
| `TeamResourcesController` (`[Route("Google/Teams/{slug}/Resources")]`) | Class | authenticated | `[Authorize]` |
| `TeamResourcesController` (the six POST actions) | Action | authenticated | `[Authorize]` on each action |
| `TeamResourcesController` (every action) | Resource | `TeamsAdmin, Admin` manage any team and Board reads any team; else `GooglePermissions.ManageResources` on the team's department (a sub-team checks its parent), only while `AllowCoordinatorsToManageResources` is on | `TeamResourceAuthorizationHandler` (an adapter over `GoogleCaller`, which `TeamResourceService` also enforces on every write) via `IAuthorizationService.AuthorizeAsync(User, team, TeamResourceManageRequirement.Instance)`; unknown slug → 404; denied → 403; a `{resourceId}` from another team → 404, nothing dispatched |
| `WorkspaceIdentityCardViewComponent` (admin detail user part) | Render | admin view only (host page admits UsersAdmin, Board, Admin); Re-run button `Admin` | `ProfileCardViewMode.Admin` + `PolicyNames.AdminOnly` |
