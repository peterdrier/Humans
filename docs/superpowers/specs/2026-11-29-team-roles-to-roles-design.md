# Moving team roles into Roles — design

Status: draft for Peter's review. Nothing here is built. Revised 2026-11-29 after an adversarial review; the changes are listed at the end.

## Problem

The Roles section shipped on 2026-11-21 beside Teams' old roles. In production the new roles are empty; every real role and its holders still sit in `team_role_definitions` / `team_role_assignments`. The Roles doc says departments move over "by hand". We want one reviewed, audited move instead, and then to delete the old roles from Teams.

Two things in the current build are wrong and get fixed on the way:

- **Roles depends on Teams.** It references `Teams.Contracts` for `RolePeriod`, `SlotPriority`, `TeamOwner.Kind` and the `ITeamRolesPart` slot. Roles must not know Teams exists.
- **The coordinator is a flag, not a permission.** `Role.IsCoordinator` and `Holding.IsCoordinator` are a second authority mechanism beside the permission list, and "coordinator" is a Teams idea living in Roles and Permissions.

## Rules this design holds to

- Roles never reads Teams and never names a Teams permission. Teams pushes its roles into Roles; Teams already references Roles (`IRoleWrite.RemoveAsync`, `IRoleOwner`).
- No data mutation in an EF migration and no unattended backfill. Moves go through `ISectionDataMigrations` on `/Debug/DataMigrations`: every row reviewed, Apply, audit entry.
- Authority is a permission, asked of Permissions. Nothing new reads `TeamMember.Role == Coordinator`.
- Nobody who holds a role today loses it.
- At every moment one place says who a team's coordinators are. A role is in the old tables or in Roles, never both.
- Retiring and dropping follow `docs/architecture/database-changes.md` (PR #2805): other deployments must have moved too.

## What exists today

| | Old (Teams) | New (Roles) |
|---|---|---|
| Role | `TeamRoleDefinition`: name, description, slot count, priorities, sort order, period, estimated hours, public, `IsManagement` | `Role`: the same fields plus owner, slug, custom slug, permission keys, `IsCoordinator` |
| Holder | `TeamRoleAssignment` → `TeamMember` → user, with slot index | `RoleAssignment` → user, with slot |
| Authority | Filling or emptying the `IsManagement` role sets `TeamMember.Role` at once; the system-team sync repairs it. Teams' temporary permission source reports coordinators with the coordinator flag | Holders of the `IsCoordinator` role are reported as coordinator; other roles grant their listed keys |

Old roles carry no narrow grants: a role either is the management role (everything) or grants nothing. At most one management role per team. Names are unique per team ignoring case and the field lengths match Roles (checked in code). Old roles have no slugs.

Permissions declared on the Team owner kind today: `Teams.Manage`, `Teams.EarlyEntry`, `Shifts.Manage`, `Shifts.Approve`, `Budget.Edit`, `Expenses.Endorse`, `Google.ManageResources`, `Store.TeamOrders`, `Tasks.Manage`. `Budget.Edit`, `Google.ManageResources` and `Store.TeamOrders` are top-level only, which is why a sub-team manager doesn't get them.

## Design

### 1. Roles stops depending on Teams

- Roles gets its own `RolePeriod` and `SlotPriority` in its contracts. The copies in `Teams.Contracts` stay for now: the old role snapshot there uses both, and `Teams.Contracts` cannot reference Roles (Roles → Auth → `Teams.Contracts` would be a circle). `teams.move-roles` maps one to the other. Tasks and Backdoor keep using the `Teams.Contracts` `SlotPriority` for task priority; this design does not touch them.
- `ITeamRolesPart`, `TeamRolesCardArgs` and `TeamRolesCardViewComponent` go. Roles publishes one public roles card that takes an `Owner`; the team page invokes it by type for `TeamOwner.Of(id)` (Teams already references Roles).
- Roles drops its `Teams.Contracts` project reference. The missing reference is the guard; no extra check.

### 2. Coordinator becomes a permission

- `Permission` gets one yes/no (working name `IncludesAll`): a holding with this key holds every permission that applies to that owner's kind, including ones declared later. This is today's coordinator rule, moved from a flag on the holding to a flag on the permission. Top-level-only still applies per permission. Admin roles are not expanded this way.
- Teams declares **`Teams.Coordinate`** on the Team owner kind with `IncludesAll` set and no admin roles. A coordinator role is an ordinary role whose permission list contains it.
- `Role.IsCoordinator` and `Holding.IsCoordinator` are removed. A holding is an owner plus keys. Teams' temporary permission source returns `Teams.Coordinate` instead of the flag; it carries every production coordinator until the move.
- Inside Roles, "a coordinator role" means a role carrying any `IncludesAll` permission, read from the permission declarations Roles already loads. That drives who-to-talk-to, the coordinators column on `/Roles/Admin`, and the rule below. Roles never names `Teams.Coordinate`, so Camps works the same way with its own key.
- Roles declares **`Roles.Manage`**: may manage the owner's roles. It applies to every owner kind: Permissions treats an empty kind list as "every kind". Roles asks Permissions for it instead of reading its own flag, so today's coordinators can manage roles on the new pages before the move.
- Who may do what on a role:
  - Admin and RolesAdmin: everything.
  - Only Admin and RolesAdmin put an `IncludesAll` permission on a role, remove it, or change the holders of a role carrying one (Peter, 2026-11-21). See open question 2.
  - A holder of `Roles.Manage` manages the other roles on that owner and below, and may tick only permissions they hold there themselves.
- The "at most one coordinator role per owner" rule disappears.
- Roles created since 2026-11-21 with `IsCoordinator` set are converted by a Roles data migration (`roles.coordinator-flag-to-permission`): each gets the one `IncludesAll` permission declared for its owner kind. Until it reports done, the code treats a flagged role as carrying that permission, so nobody loses rights between deploy and Apply. The column stops being written and is dropped later (step 6).

### 3. The move: `teams.move-roles`

Owned by Teams, registered through `ISectionDataMigrations`.

- **Reads** Teams' own role tables.
- **Writes** through one new `IRoleWrite` method (approved by Peter): an import taking the owner, the role's id and fields, and its holders by user id and slot. Roles creates the role, seats the holders and audits each.
- **Mapping:** fields copy one for one. The new role keeps the old role's id, so its audit history stays joinable. `IsManagement` → the role carries `Teams.Coordinate`. Every other role gets an empty permission list. Slot numbers, slot priorities and vacant slots are kept.
- **A role moves once.** After a role and its holders have landed in Roles, Apply deletes that role's rows from the old tables (open question 1). The old tables then hold only what is still to move. Later edits on the new pages are never undone by a second Apply, and "done" stays done.
- **A role already recreated by hand** (same owner, same name ignoring case) gets its missing holders in free slots, then the old rows are deleted.
- **Review screen** lists every (team, role, person) row to move. Rows that will not move are shown in a second list with the reason and do not count as pending:
  - role on a system team (membership is computed; Roles refuses these owners)
  - role on an inactive team
  - holder whose account is tombstoned
  - role whose name gives no link, or the same link as another role on the team ("Shift lead" / "Shift-lead"): rename one in the old page, then it moves
  - hand-made role with the same name that has too few free slots, or differs on carrying `Teams.Coordinate`: fix the new role, then it moves

  The second list needs a second row list on `DataMigrationStatus` in Base (the #2805 design has the same need).
- **Done** means no movable row is left in the old tables.
- **From this release the old role pages are read-only** and point to the new pages. Leaving a team still clears a person's old assignments as today.
- **What must change in the same release**, because moved roles leave the old tables:
  - `TeamMember.Role` is Coordinator when the person holds, on that team, an old management assignment or a new role carrying `Teams.Coordinate`. Roles tells the owner's section after a holder is added or removed (one new `IRoleOwner` method), so Teams sets the column at once, as today. The sync repairs on the same rule. Without this the sync would demote every moved coordinator.
  - Shifts' `WorkloadService` adds role hours from `IRoleService` to the hours from the old roles still left (new Shifts → Roles reference).
  - The team page takes a sub-team lead's role name from the role carrying `Teams.Coordinate`, falling back to the old management role.

Narrow grants ("Shift planner gets `Shifts.Manage`") are new capability, not migrated. They are ticked on the role's edit form afterwards.

### 4. Retiring the old roles

Nothing is retired before the #2805 design is built: until then "production reports done" says nothing about other deployments. `teams.move-roles` needs services, so it is a code migration; under that design it runs by itself on other deployments and its code is kept until the next checkpoint.

Once that holds and production's `/api/data-migrations` reports `teams.move-roles` done:

- Delete from Teams: `/Teams/{slug}/Roles/*`, the old roster card, role CRUD in `TeamService` / `TeamRepository`, the temporary permission source, `RoleDefinitions`, `ManagementRoleHolderUserIds`, the role snapshots and `RolePeriod` in `Teams.Contracts`.
- `TeamMember.Role`, Shifts' workload report and the team page read Roles only.
- At the checkpoint: delete the migration, the `IRoleWrite` import and the old role entities.

### 5. Later: the coordinator column goes

These read `TeamMember.Role == Coordinator` directly rather than asking Permissions: Consent, Guide, Users (contact-field visibility, profile view, profile badges), Shifts (signup notifications, coordinator activity, profile shifts), Teams (message options, page composition, Coordinators system team), and the dev persona seeder. Each moves to a permission check or a Roles read; then `TeamMember.Role` and `TeamCoordinatorAccess` are deleted. Recorded as debt, burned down separately.

### 6. Drops

Each its own destructive PR with Peter's approval, after the checkpoint:

- `team_role_definitions` and `team_role_assignments`. The PR lists every row still in them (the "will not move" rows) so Peter decides with the list in front of him.
- `role_definitions.coordinator`.

## Order of work

1. Roles stops depending on Teams (step 1).
2. Coordinator becomes a permission (step 2). Apply `roles.coordinator-flag-to-permission` on QA, then production.
3. `IRoleWrite` import + `teams.move-roles` + the same-release changes (step 3). Apply on QA, then production.
4. Retirement (step 4), gated on #2805.
5. Drops (step 6).
6. Coordinator-column burn-down (step 5), any time after 3.

Steps 1–3 can share a PR or split.

## New shared surface, for Peter's approval

| What | Where | Why |
|---|---|---|
| `IncludesAll` on `Permission` (working name) | Permissions | Replaces the coordinator flag on holdings |
| Empty owner-kind list means every kind | Permissions | Lets Roles declare `Roles.Manage` without naming Team |
| `Teams.Coordinate`, `Roles.Manage` | Teams, Roles | The two new permissions |
| Import method on `IRoleWrite` (approved) | Roles | The move; temporary |
| "Holder changed" method on `IRoleOwner` (name open) | Roles | Teams sets the coordinator column at once |
| Public roles card taking an `Owner` | Roles | Replaces the Teams-named slot |
| Second row list on `DataMigrationStatus` | Base | Rows that will not move, without blocking done |
| `RolePeriod`, `SlotPriority` | Roles contracts | Roles' own copies |
| Shifts → Roles project reference | Shifts | Role hours in the workload report |

## Open questions

1. **Apply deletes old role rows once they have landed in Roles.** Recommended. The other way keeps both copies, and then removing someone on the new page does not remove their rights, a rename on the new page makes Apply create a duplicate, and production never stays "done". Nothing is lost: the role and its holders are in Roles by then, and the audit log keeps the old history.
2. **Who appoints coordinators after the move.** In the old pages a coordinator can add a co-coordinator. Peter's 2026-11-21 rule for Roles is Admin and RolesAdmin only, and this design keeps it. The alternative: a coordinator may fill the coordinator role on their own team and below.
3. **Roles' own copies of the two enums now** (recommended, Roles is free of Teams in step 1), or leave them in `Teams.Contracts` until the old roles retire and keep Roles' reference until then.
4. **Camps.** Camps has its own `CampRoleDefinition` / `CampRoleAssignment` and is "next" as an owner kind. Out of scope here; nothing above assumes Team.

Decided in review, no longer open: how `Teams.Coordinate` carries the other permissions (the `IncludesAll` flag: it is the only option that lets Roles recognise a coordinator role without naming a Teams key, and it is today's rule).

## Things to check while building

- Sub-team managers: a manager becomes the holder of `Teams.Coordinate` on the sub-team; top-level-only permissions don't count there, matching today. The Coordinators system team counts top-level teams only. Confirm nothing else tells "manager" from "coordinator".
- Old audit history stays under Teams' audit actions and the old role id; because the id is kept, old and new entries share it.
- Checked in review: no authority hangs on a role name; outside Teams only Shifts' workload report reads old roles; only the audit log holds old role ids.
- GDPR: export and erasure for roles already live in Roles; Teams' role export lines go at retirement.
- Demo story: `TeamsDemoStory` seeds old roles today and Roles has no demo story. After step 3 a demo database should show roles on the new pages.
- `RoleService` asking Permissions while `CachingRoleService` is a permission source: the caching singleton still must not inject the permission service.

## Changed in this revision

- A role moves once and its old rows are deleted; the coordinator column, the workload report and the team page read both places in the same release (was: both copies live until retirement, Apply re-run before retirement).
- Retirement and drops wait for the other-deployments design; the coordinator column drop is listed.
- Roles gets its own enums instead of Teams reading them from Roles, which could not compile.
- Step 2 covers Teams' temporary permission source and the gap between deploy and Apply.
- `IncludesAll` chosen; Roles recognises coordinator roles by it; `Roles.Manage` applies to every owner kind.
- "Will not move" rows get their own list and three more reasons.
- The coordinator column is set at once through a new `IRoleOwner` method instead of waiting for the sync.
- The import keeps the old role id.
- The per-section "keep the reference out" check is dropped.
- New shared surface is listed for approval.
