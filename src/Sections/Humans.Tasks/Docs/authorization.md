<!-- freshness:triggers
  src/Sections/Humans.Tasks/Controllers/**
  src/Sections/Humans.Tasks/Authorization/**
  src/Sections/Humans.Tasks/Mcp/**
  src/Sections/Humans.Tasks/Section.cs
-->

# Tasks — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `TasksAdminController` (`/Tasks/Admin`) | Class | `TasksAdmin, Board, Admin` | `TasksPolicies.Read` |
| `TasksController` (`/Tasks`) | Class | `[Authorize]` (authenticated) | — |
| `TasksController.Index` / `Open` / `Timeline` / `Team` / `Details` | In-method | Hidden tasks and hidden teams' pages filtered by `TasksAccess.CanSee` / `CanSeeTeam`; a task or team the viewer cannot see is a 404 | `TasksAccess` |
| `TasksController.Add` / `Edit` / `Assign` / `Unassign` / `AddDependency` / `RemoveDependency` / `Approve` / `Decline` / `Delete` | In-method | `Tasks.Manage` on the task's team, else `Forbid()`; moving a task needs it on both teams | `TasksAccess.Manages` / `CanMove` |
| `TasksController.SetStatus` | In-method | A manager sets any status; a person confirmed on the task sets any but cancelled | `TasksAccess.CanSetStatus` |
| `TasksController.Claim` / `Release` / `Withdraw` | In-method | Any authenticated viewer who can see the task; the service enforces slot and state rules | `TasksAccess.CanSee` |

| `TasksTool` (`tasks`, one task with `id`) | Class | `[Authorize]`: every member; same visibility as the pages, a task or team the caller cannot see is "No such task." / "No such team." | `TasksAccess.CanSee` / `CanSeeTeam` |
| `TaskMemberTool` (`task_mine`: claim, release, withdraw, status) | Class | `[Authorize]`: every member, on a task they can see; status by `CanSetStatus` | `TasksAccess` |
| `TaskManagerTool` (`task_manage`: add, edit, delete, assign, unassign, wait_add, wait_remove, approve, decline) | Class | `[Authorize(Policy = TasksManagerPolicy.Name)]`: holds `Tasks.Manage` on some team, so only managers see the tool. Each action re-checks as the controller does: `Tasks.Manage` on the task's team (both to move), else "You may not do that." | `TasksManagerPolicy`, `TasksAccess.Manages` / `CanMove` |

Every POST carries `[ValidateAntiForgeryToken]`.

## Permissions

| Permission | Check | Resource | Who holds it |
|---|---|---|---|
| `Tasks.Manage` | `IPermissionService.GetOwnersAsync` in `TasksAccess.ForAsync` | Team `Owner`, sub-teams included | Admin, TasksAdmin everywhere; holders on the team or a parent team |

`TasksManagerPolicy` (internal, registered in `Section.AddPolicies` with `TasksManagerHandler`) admits anyone whose `IPermissionService.GetOwnersAsync(userId, Tasks.Manage)` holds a team owner, which is what `TasksAccess.ForAsync` asks. It decides who sees the `task_manage` MCP tool only (`tasks` and `task_mine` are `[Authorize]` for every member); it grants nothing the per-team checks do not.

`TasksAccess` also records whether the viewer passes `TasksPolicies.Read` (sees every task, hidden ones included; grants no write) and whether the account is active (claiming needs it).
