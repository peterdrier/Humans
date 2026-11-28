<!-- freshness:triggers
  src/Sections/Humans.Tasks/Controllers/**
  src/Sections/Humans.Tasks/Authorization/**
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

Every POST carries `[ValidateAntiForgeryToken]`.

## Permissions

| Permission | Check | Resource | Who holds it |
|---|---|---|---|
| `Tasks.Manage` | `IPermissionService.GetOwnersAsync` in `TasksAccess.ForAsync` | Team `Owner`, sub-teams included | Admin, TasksAdmin everywhere; holders on the team or a parent team |

`TasksAccess` also records whether the viewer passes `TasksPolicies.Read` (sees every task, hidden ones included; grants no write) and whether the account is active (claiming needs it).
