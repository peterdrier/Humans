# Moving team roles into Roles — design

Status: draft for Peter's review. Nothing here is built. Revised 2026-11-29 after review, then cut back on Peter's instruction: nothing new in Permissions, no new permissions, no new hooks.

## Problem

The Roles section shipped on 2026-11-21 beside Teams' old roles. In production the new roles are empty; every real role and its holders still sit in `team_role_definitions` / `team_role_assignments`. The Roles doc says departments move over "by hand". We want one reviewed, audited move instead, and then to delete the old roles from Teams.

One thing in the current build is wrong and gets fixed on the way: **Roles depends on Teams.** It references `Teams.Contracts` for `RolePeriod`, `SlotPriority`, `TeamOwner.Kind` and the `ITeamRolesPart` slot. Roles must not know Teams exists.

## Rules this design holds to

- Roles and Permissions work as they do today. The coordinator role stays a flag (`Role.IsCoordinator`); Admin and RolesAdmin set it up and fill it; its holders manage the other roles.
- Roles never reads Teams. Teams pushes its roles into Roles; Teams already references Roles (`IRoleWrite.RemoveAsync`, `IRoleOwner`).
- No data mutation in an EF migration and no unattended backfill. The move goes through `ISectionDataMigrations` on `/Debug/DataMigrations`: every row reviewed, Apply, audit entry.
- Nobody who holds a role today loses it.
- A role is in the old tables or in Roles, never both.
- Retiring and dropping follow `docs/architecture/database-changes.md` (PR #2805): other deployments must have moved too.

## What exists today

| | Old (Teams) | New (Roles) |
|---|---|---|
| Role | `TeamRoleDefinition`: name, description, slot count, priorities, sort order, period, estimated hours, public, `IsManagement` | `Role`: the same fields plus owner, slug, custom slug, permission keys, `IsCoordinator` |
| Holder | `TeamRoleAssignment` → `TeamMember` → user, with slot index | `RoleAssignment` → user, with slot |
| Authority | Filling or emptying the `IsManagement` role sets `TeamMember.Role` at once; the system-team sync repairs it. Teams' temporary permission source reports coordinators | Holders of the `IsCoordinator` role hold everything; other roles grant their listed keys |

Old roles carry no narrow grants: a role either is the management role (everything) or grants nothing. At most one management role per team, the same as one coordinator role per owner. Names are unique per team ignoring case and the field lengths match Roles (checked in code). Old roles have no slugs.

## Design

### 1. Roles stops depending on Teams

- Roles gets its own `RolePeriod` and `SlotPriority` in its contracts. The copies in `Teams.Contracts` stay for now: the old role snapshot there uses both, and `Teams.Contracts` cannot reference Roles (Roles → Auth → `Teams.Contracts` would be a circle). The move maps one to the other. Tasks and Backdoor keep using the `Teams.Contracts` `SlotPriority` for task priority; this design does not touch them.
- `ITeamRolesPart`, `TeamRolesCardArgs` and `TeamRolesCardViewComponent` go. Roles publishes one public roles card that takes an `Owner`; the team page invokes it by type for `TeamOwner.Of(id)` (Teams already references Roles).
- Roles drops its `Teams.Contracts` project reference.

### 2. The move: `teams.move-roles`

Owned by Teams, registered through `ISectionDataMigrations`.

- **Reads** Teams' own role tables.
- **Writes** through one new `IRoleWrite` method (approved by Peter): an import taking the owner, the role's id and fields, and its holders by user id and slot. Roles creates the role, seats the holders and audits each.
- **Mapping:** fields copy one for one. The new role keeps the old role's id, so its audit history stays joinable. `IsManagement` → `IsCoordinator`. Every role gets an empty permission list. Slot numbers, slot priorities and vacant slots are kept.
- **A role moves once.** After a role and its holders have landed in Roles, Apply deletes that role's rows from the old tables (open question 1). The old tables then hold only what is still to move. Later edits on the new pages are never undone by a second Apply, and "done" stays done.
- **A role already recreated by hand** (same owner, same name ignoring case) gets its missing holders in free slots, then the old rows are deleted.
- **Review screen** lists every (team, role, person) row to move. A row that cannot move yet stays in the list with the reason, and Apply skips it:
  - the role's name gives no link, or the same link as another role on the team ("Shift lead" / "Shift-lead"): rename it in the old page
  - a hand-made role with the same name has too few free slots, or differs on being the coordinator role: fix the new role
- A holder whose account is tombstoned is not seated; the role still moves.
- Roles on system teams and inactive teams are not moved and not listed: Roles takes neither owner. They stay in the old tables until the drop PR, which lists them.
- **Done** means nothing is left in the list.

**What must change in the same release**, because moved roles leave the old tables. None of it needs new public surface:

- The system-team sync sets `TeamMember.Role` to Coordinator when the person holds an old management assignment or sits in the team's coordinator role in Roles (read through `IRoleService`). Without this the sync would demote every moved coordinator.
- Teams' temporary permission source counts old management-role holders only, not the column. Moved coordinators get their rights from Roles' own source, so removing one on the new page removes the rights at once.
- Shifts' `WorkloadService` adds role hours from `IRoleService` to the hours from the old roles still left (new Shifts → Roles project reference).
- The team page takes a sub-team lead's role name from the coordinator role in Roles, falling back to the old management role.

Known lag: after a coordinator is added or removed on the new page, the things that read the column (badges, contact-field visibility, the Coordinators system team) follow at the next sync run. Permissions follow at once.

Narrow grants ("Shift planner gets `Shifts.Manage`") are new capability, not migrated. They are ticked on the role's edit form afterwards.

### 3. Retiring the old roles

Nothing is retired before the #2805 design is built: until then "production reports done" says nothing about other deployments. `teams.move-roles` needs services, so it is a code migration; under that design it runs by itself on other deployments and its code is kept until the next checkpoint.

Once that holds and production's `/api/data-migrations` reports `teams.move-roles` done:

- Delete from Teams: `/Teams/{slug}/Roles/*`, the old roster card, role CRUD in `TeamService` / `TeamRepository`, the temporary permission source, `RoleDefinitions`, `ManagementRoleHolderUserIds`, the role snapshots and `RolePeriod` in `Teams.Contracts`.
- The sync, Shifts' workload report and the team page read Roles only.
- At the checkpoint: delete the migration, the `IRoleWrite` import and the old role entities.

### 4. Drop

Its own destructive PR with Peter's approval, after the checkpoint: `team_role_definitions` and `team_role_assignments`. The PR lists every row still in them.

### 5. Later: the coordinator column goes

These read `TeamMember.Role == Coordinator` directly rather than asking Permissions: Consent, Guide, Users (contact-field visibility, profile view, profile badges), Shifts (signup notifications, coordinator activity, profile shifts), Teams (message options, page composition, Coordinators system team), and the dev persona seeder. Each moves to a permission check or a Roles read; then `TeamMember.Role` and `TeamCoordinatorAccess` are deleted. Recorded as debt, burned down separately.

## Order of work

1. Roles stops depending on Teams (step 1).
2. `IRoleWrite` import + `teams.move-roles` + the same-release changes (step 2). Apply on QA, then production.
3. Retirement (step 3), gated on #2805.
4. Drop (step 4).
5. Coordinator-column burn-down (step 5), any time after 2.

Steps 1 and 2 can share a PR or split.

## New public surface

| What | Where | Why |
|---|---|---|
| Import method on `IRoleWrite` (approved) | Roles | The move; temporary |
| Public roles card taking an `Owner` | Roles | Replaces the Teams-named slot |
| `RolePeriod`, `SlotPriority` | Roles contracts | Roles' own copies |
| Shifts → Roles project reference | Shifts | Role hours in the workload report |

## Open questions

1. **Apply deletes old role rows once they have landed in Roles.** Recommended. The other way keeps both copies, and then removing someone on the new page does not remove their rights, a rename on the new page makes Apply create a duplicate, and production never stays "done". Nothing is lost: the role and its holders are in Roles by then, and the audit log keeps the old history.
2. **Roles' own copies of the two enums now** (recommended, Roles is free of Teams in step 1), or leave them in `Teams.Contracts` until the old roles retire and keep Roles' reference until then.

Not in scope: Camps as an owner kind. Nothing above assumes Team.

## Things to check while building

- One change people will notice: in the old pages a coordinator can add a co-coordinator. In Roles only Admin and RolesAdmin fill the coordinator role (Peter, 2026-11-21).
- Sub-team managers: a manager becomes the holder of the sub-team's coordinator role; top-level-only permissions don't count there, matching today. The Coordinators system team counts top-level teams only. Confirm nothing else tells "manager" from "coordinator".
- Checked in review: no authority hangs on a role name; outside Teams only Shifts' workload report reads old roles; only the audit log holds old role ids.
- GDPR: export and erasure for roles already live in Roles; Teams' role export lines go at retirement.
- Demo story: `TeamsDemoStory` seeds old roles today and Roles has no demo story. After step 2 a demo database should show roles on the new pages.
