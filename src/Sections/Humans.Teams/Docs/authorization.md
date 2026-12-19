<!-- freshness:triggers
  src/Sections/Humans.Teams/Controllers/**
  src/Sections/Humans.Teams/Contracts/HumansTeamControllerBase.cs
  src/Sections/Humans.Teams/Authorization/**
  src/Sections/Humans.Teams/Section.cs
-->
<!-- freshness:flag-on-change
  Route/attribute table below is read off the controllers; any auth attribute or resolver change moves a row.
-->

# Teams — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `TeamController` | Class | `[Authorize]` (authenticated) | — |
| `TeamController.Index` | Action | `AllowAnonymous` | Override |
| `TeamController.Details` | Action | `AllowAnonymous` | Override |
| `TeamController.Tree` | Action | `AllowAnonymous` | Override (`/Teams/Tree` department tree; hidden and system teams never listed; anonymous viewers see only public-page departments and get links only to public/promoted teams — `TeamDirectoryBuilder.BuildTree(..., isAuthenticated)`) |
| `TeamController.Summary` | Action | `TeamsAdmin, Board, Admin` | `TeamsPolicies.Read` |
| `TeamController.CreateTeam` (GET/POST) | Action | `TeamsAdmin, Admin` | `TeamsPolicies.Manage` |
| `TeamController.EditTeam` (GET) | Action | `TeamsAdmin, Board, Admin` | `TeamsPolicies.Read` (the Save button shows only to `TeamsPolicies.Manage`) |
| `TeamController.EditTeam` (POST) | Action | `TeamsAdmin, Admin` | `TeamsPolicies.Manage` |
| `TeamController.DeleteTeam` / `EraseMembers` | Action | `Admin` | `PolicyNames.AdminOnly` |
| `TeamController.GetTeamGoogleResources` | Action | `TeamsAdmin, Board, Admin` | `TeamsPolicies.Read` |
| `TeamController.EditTeam` (POST) runtime guard | In-method | `authorizationService.AuthorizeAsync(User, PolicyNames.AdminOnly)` — non-Admin editors post no `IsSensitive` value (checkbox is `authorize-policy="AdminOnly"`-suppressed), so the flag is passed as leave-unchanged unless the editor is a global Admin. View-model hygiene, not the gate: it keeps a suppressed checkbox from reading as "set it to false" | `PolicyNames.AdminOnly` |
| `TeamService.UpdateTeamAsync` `IsSensitive` write | In-method | `RequireAdminAsync()` (the caller must be an Admin in Auth's role cache) when the call changes the flag — the enforcement point for the invariant, so no caller can set `IsSensitive` around Edit Team. A call passing the flag's current value is not a write and is not gated | `RoleNames.Admin` via `ISystemRoleService.IsUserAdminAsync` |
| `TeamMessageController` | Class | `[Authorize]` (authenticated); `GET`/`POST /Teams/{teamId}/SendMessage/{id}`. In-method: the team must be in `ITeamMessageOptionsProvider`'s list for the viewer (coordinator of an active team with a linked, synced group) or 403 — Admin and TeamsAdmin get no bypass; an opted-out recipient or self-send redirects to the profile. POST carries an anti-forgery token. | `[Authorize]` on the class, `[ValidateAntiForgeryToken]` on the POST |
| `TeamMessageButtonsViewComponent` | `Profile` user part | Any authenticated viewer on another member's profile; renders nothing on the viewer's own profile, for an opted-out recipient, or when the viewer may send as no team. `TeamMessageController` re-checks. | — |
| `TeamAdminController` | Class | `[Authorize]` (authenticated) | Coordinator checks at runtime via `HumansTeamControllerBase` |
| `TeamAdminController.Roles` / `EditRole` / `ToggleManagement` | In-method | `TeamsAdmin, Admin` | `AuthorizationService.AuthorizeAsync(User, TeamsPolicies.Manage)` — drives the management toggle on the role form; `ToggleManagement` forbids everyone else (coordinators reach the page through `ResolveTeamManagementAsync` but cannot flip a role's management flag) |
| `TeamAdminController.Roster` | Action | `Board, Admin` | `PolicyNames.BoardOrAdmin` (narrows the coordinator-reachable `ResolveTeamViewAsync` down to Board-or-Admin only — coordinators don't see the full-name roster; the read resolver is what lets Board through, since Board holds no team-management right) |
| `TeamAdminController` runtime guards (most actions) | In-method | `authorizationService.AuthorizeAsync(User, TeamOwner.Of(team.Id), TeamPermissionRequirements.Manage)` via `ResolveTeamManagementAsync` | Permission (see below) |
| `TeamAdminController.Members` (GET) | In-method | The team's managers, or `TeamsPolicies.Read` (Board) via `ResolveTeamViewAsync`; Board gets `CanManage = false`, so no approve, reject, add, remove or email controls | Resource-based, then `TeamsPolicies.Read` |
| `TeamAdminController.EarlyEntry` / `EarlyEntry/Add` / `EarlyEntry/Edit` / `EarlyEntry/Remove` / `EarlyEntry/LookupTicket` | In-method | `authorizationService.AuthorizeAsync(User, TeamOwner.Of(team.Id), TeamPermissionRequirements.EarlyEntry)` via `ResolveEarlyEntryManagementAsync` (Admin/TeamsAdmin any team; EarlyEntryAdmin any team; holder on the team or its department; Board reads the Early Entry roster instead) | Permission (see below) |

## MCP

`TeamsManagerPolicy` uses `TeamsManagerHandler` for `TeamsManagerRequirement` in [the policy source](../Authorization/TeamsManagerPolicy.cs). Discovery requires a user id and Admin, TeamsAdmin or a team owner with `Teams.Manage`. The target checks below still apply.

- `teams` uses browser directory and detail visibility. `managed=true` returns the caller's readable teams with `Teams.Manage`.
- `team_manage` is visible to Admin, TeamsAdmin or a holder of `Teams.Manage`. The add and edit actions require `TeamsPolicies.Manage`. The page action checks `Teams.Manage` for the target on every call. Board alone has no write access.

## Permissions

| Permission | Requirement | Resource | Who holds it |
|---|---|---|---|
| `Teams.Manage` | `TeamPermissionRequirements.Manage` (Permissions' `PermissionRequirement`) | `Owner` (`TeamOwner.Of(team.Id)`) | Admin, TeamsAdmin everywhere; holders on the team or its department. Board: none |
| `EarlyEntry.Manage` | `TeamPermissionRequirements.EarlyEntry` | `Owner` | Admin, TeamsAdmin, EarlyEntryAdmin everywhere; holders on the team or its department |
